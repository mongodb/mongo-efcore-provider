/* Copyright 2023-present MongoDB Inc.
 *
 * Licensed under the Apache License, Version 2.0 (the "License");
 * you may not use this file except in compliance with the License.
 * You may obtain a copy of the License at
 *
 * http://www.apache.org/licenses/LICENSE-2.0
 *
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS,
 * WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
 * See the License for the specific language governing permissions and
 * limitations under the License.
 */

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using MongoDB.Bson;
using MongoDB.EntityFrameworkCore.Diagnostics;
using MongoDB.EntityFrameworkCore.Query.NativeTranslation;
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.FunctionalTests.Utilities;
using MongoDB.EntityFrameworkCore.Infrastructure;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Query;

/// <summary>
/// An aggregate or quantifier over a cross-document collection reached through a collection navigation, in a <c>Where</c>
/// or an <c>OrderBy</c>/<c>ThenBy</c> Hand-computed over raw seeds with an empty group and orders whose customer is dangling or null.
/// <para>
/// <see cref="MongoQueryProvider.NativeOnly"/> and <see cref="MongoQueryProvider.Native"/> must answer exactly. The explicit
/// <see cref="MongoQueryProvider.DriverLinq"/> leg may answer correctly or refuse loudly, never answer wrongly.
/// </para>
/// </summary>
public class NativeReferencedCollectionPredicateTests(TemporaryDatabaseFixture database) : IClassFixture<TemporaryDatabaseFixture>
{
    public class Cust
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public List<Ord> Orders { get; set; } = [];
    }

    public class Ord
    {
        public int Id { get; set; }
        public int Total { get; set; }
        public string? CustId { get; set; }
        public Dictionary<string, string>? Labels { get; set; }
        public Cust? Cust { get; set; }
    }

    private static readonly Dictionary<string, string> NeZzz = new() { ["$ne"] = "zzz" };

    // A1: 10, 20, 600 | A2: 700 | B1: 30 | C0: none. Order 6 is dangling (ZZ), 7 has no customer.
    // Only order 1 has Labels ({ color: red }); no stored Labels equals an operator-shaped dictionary.
    private string[] Seed()
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var names = new[]
        {
            TemporaryDatabaseFixtureBase.CreateCollectionName("rcpCusts") + suffix,
            TemporaryDatabaseFixtureBase.CreateCollectionName("rcpOrds") + suffix
        };

        database.MongoDatabase.GetCollection<BsonDocument>(names[0]).InsertMany(
        [
            new BsonDocument { { "_id", "A1" }, { "Name", "Alpha1" } },
            new BsonDocument { { "_id", "A2" }, { "Name", "Alpha2" } },
            new BsonDocument { { "_id", "B1" }, { "Name", "Beta1" } },
            new BsonDocument { { "_id", "C0" }, { "Name", "Nobody" } }
        ]);
        database.MongoDatabase.GetCollection<BsonDocument>(names[1]).InsertMany(
        [
            new BsonDocument { { "_id", 1 }, { "Total", 10 }, { "CustId", "A1" }, { "Labels", new BsonDocument("color", "red") } },
            new BsonDocument { { "_id", 2 }, { "Total", 20 }, { "CustId", "A1" } },
            new BsonDocument { { "_id", 3 }, { "Total", 600 }, { "CustId", "A1" } },
            new BsonDocument { { "_id", 4 }, { "Total", 700 }, { "CustId", "A2" } },
            new BsonDocument { { "_id", 5 }, { "Total", 30 }, { "CustId", "B1" } },
            new BsonDocument { { "_id", 6 }, { "Total", 40 }, { "CustId", "ZZ" } },
            new BsonDocument { { "_id", 7 }, { "Total", 50 }, { "CustId", BsonNull.Value } }
        ]);
        return names;
    }

    /// <summary>NativeOnly and Native answer exactly; DriverLinq answers exactly or refuses.</summary>
    private void Assert3(Func<Ctx, List<string>> query, List<string> expected)
    {
        var names = Seed();
        foreach (var mode in new[] { MongoQueryProvider.NativeOnly, MongoQueryProvider.Native, MongoQueryProvider.DriverLinq })
        {
            using var db = Create(names, mode);
            List<string>? rows = null;
            try
            {
                rows = query(db);
            }
            catch (Exception) when (mode == MongoQueryProvider.DriverLinq)
            {
            }

            if (rows is not null)
            {
                Assert.True(expected.SequenceEqual(rows), $"{mode} returned [{string.Join(", ", rows)}], expected [{string.Join(", ", expected)}]");
            }
            else
            {
                Assert.Equal(MongoQueryProvider.DriverLinq, mode);
            }
        }
    }

    private static List<string> Ids(IQueryable<Cust> q) => q.AsEnumerable().Select(c => c.Id).ToList();

    private static List<string> SortedIds(IQueryable<Cust> q) => q.AsEnumerable().Select(c => c.Id).OrderBy(s => s).ToList();

    [Fact]
    public void Where_Any_with_a_predicate()
        => Assert3(db => SortedIds(db.Set<Cust>().Where(c => c.Orders.Any(o => o.Total > 100))), ["A1", "A2"]);

    [Fact]
    public void Where_not_Any_with_a_predicate_keeps_the_empty_group()
        => Assert3(db => SortedIds(db.Set<Cust>().Where(c => !c.Orders.Any(o => o.Total > 100))), ["B1", "C0"]);

    [Fact]
    public void Where_Any_without_a_predicate()
        => Assert3(db => SortedIds(db.Set<Cust>().Where(c => c.Orders.Any())), ["A1", "A2", "B1"]);

    [Fact]
    public void Where_All_with_a_predicate_keeps_the_empty_group()
        => Assert3(db => SortedIds(db.Set<Cust>().Where(c => c.Orders.All(o => o.Total > 15))), ["A2", "B1", "C0"]);

    [Fact]
    public void Where_Count_with_a_predicate_compared()
        => Assert3(db => SortedIds(db.Set<Cust>().Where(c => c.Orders.Count(o => o.Total > 15) > 1)), ["A1"]);

    [Fact]
    public void Where_Sum_compared()
        => Assert3(db => SortedIds(db.Set<Cust>().Where(c => c.Orders.Sum(o => o.Total) > 100)), ["A1", "A2"]);

    [Fact]
    public void Where_nullable_Max_compared_never_matches_the_empty_group()
        // C# null < 650 is false; the aggregation $lt would order null below every number and answer true.
        => Assert3(db => SortedIds(db.Set<Cust>().Where(c => c.Orders.Max(o => (int?)o.Total) < 650)), ["A1", "B1"]);

    [Fact]
    public void Where_nullable_Min_is_null_only_for_the_empty_group()
        => Assert3(db => SortedIds(db.Set<Cust>().Where(c => c.Orders.Min(o => (int?)o.Total) == null)), ["C0"]);

    [Fact]
    public void Where_two_quantifiers_combined()
        => Assert3(db => SortedIds(db.Set<Cust>().Where(c => c.Orders.Any(o => o.Total > 100) && c.Orders.Count > 1)), ["A1"]);

    [Fact]
    public void Where_a_computed_Sum_compared()
        => Assert3(db => SortedIds(db.Set<Cust>().Where(c => c.Orders.Sum(o => o.Total * 2) > 1300)), ["A2"]);

    [Fact]
    public void OrderBy_a_computed_Sum_then_key()
        => Assert3(db => Ids(db.Set<Cust>().OrderByDescending(c => c.Orders.Sum(o => o.Total + o.Id)).ThenBy(c => c.Id)),
            ["A2", "A1", "B1", "C0"]);

    private static List<string> CountAbove(Ctx db, int cutoff)
        => SortedIds(db.Set<Cust>().Where(c => c.Orders.Count(o => o.Total > cutoff) > 0));

    [Theory]
    [InlineData(MongoQueryProvider.NativeOnly)]
    [InlineData(MongoQueryProvider.Native)]
    public void Where_parameterized_predicate_is_read_per_execution(MongoQueryProvider mode)
    {
        var names = Seed();

        using var db = Create(names, mode);
        NativeModeAssert.TwiceWithDifferentValues(v => CountAbove(db, (int)v!), 15, ["A1", "A2", "B1"], 650, ["A2"]);
    }

    [Fact]
    public void OrderBy_Count_descending_then_key()
        => Assert3(db => Ids(db.Set<Cust>().OrderByDescending(c => c.Orders.Count).ThenBy(c => c.Id)), ["A1", "A2", "B1", "C0"]);

    [Fact]
    public void OrderBy_Sum_then_key_with_Take()
        => Assert3(db => Ids(db.Set<Cust>().OrderBy(c => c.Orders.Sum(o => o.Total)).ThenBy(c => c.Id).Take(2)), ["C0", "B1"]);

    [Fact]
    public void OrderBy_nullable_Min_puts_the_empty_group_first()
        => Assert3(db => Ids(db.Set<Cust>().OrderBy(c => c.Orders.Min(o => (int?)o.Total)).ThenBy(c => c.Id)), ["C0", "A1", "B1", "A2"]);

    [Fact]
    public void OrderBy_key_then_ThenBy_aggregate_shares_one_sort()
        // Names are unique, so the primary key alone decides: [A1, A2, B1, C0]. The ThenBy aggregate must only break ties (there are
        // none). Two separate $sort stages would let the later one win and answer by Sum alone: [A2, A1, B1, C0].
        => Assert3(db => Ids(db.Set<Cust>().OrderBy(c => c.Name).ThenByDescending(c => c.Orders.Sum(o => o.Total))),
            ["A1", "A2", "B1", "C0"]);

    [Fact]
    public void Where_Any_then_OrderBy_Count_then_Take()
        => Assert3(db => Ids(db.Set<Cust>().Where(c => c.Orders.Any()).OrderByDescending(c => c.Orders.Count).ThenBy(c => c.Id).Take(2)),
            ["A1", "A2"]);

    [Fact]
    public void Take_then_Where_Any_pages_before_filtering()
        => Assert3(db => SortedIds(db.Set<Cust>().OrderBy(c => c.Id).Take(3).Where(c => c.Orders.Any(o => o.Total > 100))), ["A1", "A2"]);

    // A dictionary parameter whose first key is an operator must be compared as a value inside the lookup's predicate.
    [Fact]
    public void Where_Any_with_an_operator_shaped_dictionary_parameter_matches_nothing()
    {
        var ne = NeZzz;
        Assert3(db => SortedIds(db.Set<Cust>().Where(c => c.Orders.Any(o => o.Labels == ne))), []);
    }

    [Fact]
    public void Projected_Count_with_an_operator_shaped_dictionary_parameter_counts_nothing()
    {
        var ne = NeZzz;
        var red = new Dictionary<string, string> { ["color"] = "red" };
        Assert3(db => db.Set<Cust>().OrderBy(c => c.Id)
                .Select(c => new { c.Id, Ne = c.Orders.Count(o => o.Labels == ne), Red = c.Orders.Count(o => o.Labels == red) })
                .AsEnumerable().Select(r => $"{r.Id}:{r.Ne}:{r.Red}").ToList(),
            ["A1:0:1", "A2:0:0", "B1:0:0", "C0:0:0"]);
    }

    // What the lookup brings back depends on what reads it: a bare Count only needs the count and a bare Any one id, whereas
    // anything that reads the elements keeps the whole array. Results are checked on every shape; the MQL pins the cheap forms.
    private (List<string> Rows, string Mql) RunNativeOnly(Func<Ctx, List<string>> query)
    {
        var names = Seed();
        var (loggerFactory, spy) = Utilities.SpyLoggerProvider.Create();
        var options = new DbContextOptionsBuilder<Ctx>()
            .UseMongoDB(database.Client, database.MongoDatabase.DatabaseNamespace.DatabaseName, o => o.UseQueryProvider(MongoQueryProvider.NativeOnly))
            .ReplaceService<IModelCacheKeyFactory, UniqueModelCacheKeyFactory>()
            .UseLoggerFactory(loggerFactory)
            .EnableSensitiveDataLogging()
            .ConfigureWarnings(w => w.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning))
            .Options;
        using var db = new Ctx(options, names);
        var rows = query(db);
        return (rows, spy.GetLogMessageByEventId(MongoEventId.ExecutedMqlQuery)!);
    }

    [Fact]
    public void A_lookup_only_Count_reads_returns_the_count_not_the_orders()
    {
        var (rows, mql) = RunNativeOnly(db => Ids(db.Set<Cust>().Where(c => c.Orders.Count > 1).OrderBy(c => c.Id)));

        Assert.Equal(["A1"], rows);
        Assert.Contains("\"pipeline\" : [{ \"$count\" : \"n\" }]", mql);
    }

    [Fact]
    public void A_projected_Count_returns_the_count_not_the_orders()
    {
        var (rows, mql) = RunNativeOnly(db => db.Set<Cust>().OrderBy(c => c.Id).Select(c => new { c.Id, N = c.Orders.Count() }).AsEnumerable()
            .Select(x => $"{x.Id}:{x.N}").ToList());

        Assert.Equal(["A1:3", "A2:1", "B1:1", "C0:0"], rows);
        Assert.Contains("$count", mql);
    }

    [Fact]
    public void A_lookup_only_a_bare_Any_reads_returns_one_id()
    {
        var (rows, mql) = RunNativeOnly(db => Ids(db.Set<Cust>().Where(c => c.Orders.Any()).OrderBy(c => c.Id)));

        Assert.Equal(["A1", "A2", "B1"], rows);
        Assert.Contains("\"pipeline\" : [{ \"$limit\" : 1 }, { \"$project\" : { \"_id\" : 1 } }]", mql);
        Assert.DoesNotContain("$count", mql);
    }

    [Fact]
    public void A_negated_bare_Any_keeps_the_empty_group()
    {
        var (rows, mql) = RunNativeOnly(db => Ids(db.Set<Cust>().Where(c => !c.Orders.Any()).OrderBy(c => c.Id)));

        Assert.Equal(["C0"], rows);
        Assert.Contains("\"$limit\" : 1", mql);
    }

    [Fact]
    public void Count_and_Any_of_one_navigation_share_a_count_lookup()
    {
        var (rows, mql) = RunNativeOnly(db => Ids(db.Set<Cust>().Where(c => c.Orders.Any() && c.Orders.Count < 3).OrderBy(c => c.Id)));

        Assert.Equal(["A2", "B1"], rows);
        Assert.Contains("$count", mql);
    }

    [Fact]
    public void A_Count_beside_an_aggregate_over_the_elements_keeps_the_whole_array()
    {
        var (rows, mql) = RunNativeOnly(db => Ids(db.Set<Cust>().Where(c => c.Orders.Count > 0 && c.Orders.Sum(o => o.Total) > 100).OrderBy(c => c.Id)));

        Assert.Equal(["A1", "A2"], rows);
        Assert.DoesNotContain("$count", mql);
    }

    [Fact]
    public void A_bare_Any_beside_Any_with_a_predicate_keeps_the_whole_array()
    {
        var (rows, mql) = RunNativeOnly(db => Ids(db.Set<Cust>().Where(c => c.Orders.Any() && c.Orders.Any(o => o.Total > 100)).OrderBy(c => c.Id)));

        Assert.Equal(["A1", "A2"], rows);
        Assert.DoesNotContain("\"$limit\" : 1", mql);
    }

    // A count-shaped or presence-shaped lookup has no array to index or wrap: negating it must still translate and answer exactly. NativeOnly and
    // Native must answer; DriverLinq may refuse (Assert3).
    [Fact]
    public void Where_not_Count_greater_than()
        => Assert3(db => SortedIds(db.Set<Cust>().Where(c => !(c.Orders.Count > 1))), ["A2", "B1", "C0"]);

    // Count > null is false, so its negation keeps every row; inverting to Count <= null would drop them all. The native path cannot prove the
    // threshold non-null, so it declines rather than answer wrong: NativeOnly refuses, and Native's driver fallback cannot run a cross-collection
    // query either, so no mode returns rows.
    [Fact]
    public void Where_not_Count_greater_than_a_null_threshold_is_refused_rather_than_answered_wrong()
    {
        var names = Seed();
        int? threshold = null;
        List<string> Run(Ctx db) => SortedIds(db.Set<Cust>().Where(c => !(c.Orders.Count > threshold)));

        using (var nativeOnly = Create(names, MongoQueryProvider.NativeOnly))
            Assert.Throws<NativeTranslationNotSupportedException>(() => Run(nativeOnly));

        using (var native = Create(names, MongoQueryProvider.Native))
            Assert.Throws<InvalidOperationException>(() => Run(native));
    }

    [Fact]
    public void Where_not_Count_with_a_parameter_threshold()
    {
        var threshold = 1;
        Assert3(db => SortedIds(db.Set<Cust>().Where(c => !(c.Orders.Count > threshold))), ["A2", "B1", "C0"]);
    }

    [Fact]
    public void Where_not_Any_after_an_OrderBy_Count()
        => Assert3(db => Ids(db.Set<Cust>().OrderBy(c => c.Orders.Count()).ThenBy(c => c.Id).Where(c => !c.Orders.Any())), ["C0"]);

    [Fact]
    public void Where_Count_positive_and_not_Any_is_empty()
        => Assert3(db => SortedIds(db.Set<Cust>().Where(c => c.Orders.Count > 0 && !c.Orders.Any())), []);

    [Fact]
    public void Where_not_Count_or_Any()
        => Assert3(db => SortedIds(db.Set<Cust>().Where(c => !(c.Orders.Count > 2 || c.Orders.Any(o => o.Total > 650)))), ["B1", "C0"]);

    [Fact]
    public void Where_LongCount()
        => Assert3(db => SortedIds(db.Set<Cust>().Where(c => c.Orders.LongCount() > 1)), ["A1"]);

    [Fact]
    public void Where_Count_equals_zero_or_greater_than_two()
        => Assert3(db => SortedIds(db.Set<Cust>().Where(c => c.Orders.Count == 0 || c.Orders.Count > 2)), ["A1", "C0"]);

    [Fact]
    public void OrderBy_Count_then_id()
        => Assert3(db => Ids(db.Set<Cust>().OrderBy(c => c.Orders.Count()).ThenBy(c => c.Id)), ["C0", "A2", "B1", "A1"]);

    [Fact]
    public void Include_with_a_Count_filter_keeps_the_orders()
    {
        var names = Seed();
        using var db = Create(names, MongoQueryProvider.NativeOnly);
        var rows = db.Set<Cust>().Include(c => c.Orders).Where(c => c.Orders.Count > 1).ToList();

        var cust = Assert.Single(rows);
        Assert.Equal("A1", cust.Id);
        Assert.Equal([1, 2, 3], cust.Orders.Select(o => o.Id).OrderBy(i => i));
    }

    private Ctx Create(string[] names, MongoQueryProvider mode)
    {
        var options = new DbContextOptionsBuilder<Ctx>()
            .UseMongoDB(database.Client, database.MongoDatabase.DatabaseNamespace.DatabaseName, o => o.UseQueryProvider(mode))
            .ReplaceService<IModelCacheKeyFactory, UniqueModelCacheKeyFactory>()
            .ConfigureWarnings(w => w.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning))
            .Options;
        return new Ctx(options, names);
    }

    private sealed class UniqueModelCacheKeyFactory : IModelCacheKeyFactory
    {
        private static int _count;
        public object Create(DbContext context, bool designTime) => Interlocked.Increment(ref _count);
    }

    private sealed class Ctx(DbContextOptions<Ctx> options, string[] names) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder mb)
        {
            mb.Entity<Cust>().ToCollection(names[0]);
            mb.Entity<Ord>(b =>
            {
                b.ToCollection(names[1]);
                b.HasOne(o => o.Cust).WithMany(c => c.Orders).HasForeignKey(o => o.CustId);
            });
        }
    }
}
