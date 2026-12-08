/* Copyright 2026-present MongoDB Inc.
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

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using MongoDB.EntityFrameworkCore.Diagnostics;
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.FunctionalTests.Utilities;
using MongoDB.EntityFrameworkCore.Infrastructure;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Query;

/// <summary>
/// Shapes the driver-LINQ bridge must translate exactly as it always has, pinned to <see cref="MongoQueryProvider.DriverLinq"/>
/// so they do not depend on the default query provider.
/// </summary>
public class DriverLinqBridgeTests(TemporaryDatabaseFixture database)
    : IClassFixture<TemporaryDatabaseFixture>
{
    // A collection Include is served by the $lookup it stages. The bridge must not stage a second, plain keyed $lookup for the
    // same foreign-key correlation: it is never read, and it runs ahead of the filter, so every document is joined first.
    [Fact]
    public void Collection_Include_stages_a_single_lookup()
    {
        var (customers, orders) = Names(nameof(Collection_Include_stages_a_single_lookup));
        var (loggerFactory, spy) = SpyLoggerProvider.Create();
        using var db = Seed(customers, orders, loggerFactory);

        var result = db.Customers.Include(c => c.Orders).Where(c => c.Id == "A").ToList();

        var customer = Assert.Single(result);
        Assert.Equal(2, customer.Orders.Count);

        var mql = spy.GetLogMessageByEventId(MongoEventId.ExecutedMqlQuery);
        Assert.Equal(1, CountOf(mql, "$lookup"));
        Assert.True(
            mql.IndexOf("$match", StringComparison.Ordinal) < mql.IndexOf("$lookup", StringComparison.Ordinal),
            "The filter must run before the join: " + mql);
    }

    // A join onto the result of a GroupBy has no lookup to replace it. Dropping it silently returns the outer rows with an empty
    // inner side, which is wrong data, so the query must be refused instead.
    [Fact]
    public void Join_onto_a_GroupBy_aggregate_is_refused_rather_than_dropped()
    {
        var (customers, orders) = Names(nameof(Join_onto_a_GroupBy_aggregate_is_refused_rather_than_dropped));
        var (loggerFactory, spy) = SpyLoggerProvider.Create();
        using var db = Seed(customers, orders, loggerFactory);

        var query = from x in db.Orders
                .GroupBy(o => o.CustomerId)
                .Where(g => g.Count() > 1)
                .Select(g => new { CustomerId = g.Key, LastOrderId = g.Max(o => o.Id) })
            join c in db.Customers on x.CustomerId equals c.Id
            join o in db.Orders on x.LastOrderId equals o.Id
            select new { c, o };

        var exception = Assert.Throws<InvalidOperationException>(() => query.ToList());
        Assert.StartsWith("The LINQ expression ", exception.Message);

        // Refused while translating, so no pipeline reached the server or the log.
        Assert.DoesNotContain(
            spy.Loggers.Values.SelectMany(l => l.Records), r => r.EventId == MongoEventId.ExecutedMqlQuery);
    }

    // Controls for the guard above: joins that are supported must keep working under DriverLinq.
    [Fact]
    public void An_explicit_Join_still_works()
    {
        var (customers, orders) = Names(nameof(An_explicit_Join_still_works));
        using var db = Seed(customers, orders, loggerFactory: null);

        var result = db.Orders.Join(db.Customers, o => o.CustomerId, c => c.Id, (o, c) => new { OrderId = o.Id, CustomerId = c.Id })
            .OrderBy(r => r.OrderId).ToList();

        Assert.Equal(["1:A", "2:A", "3:B"], result.Select(r => $"{r.OrderId}:{r.CustomerId}").ToArray());
    }

    [Fact]
    public void A_GroupJoin_with_a_count_still_works()
    {
        var (customers, orders) = Names(nameof(A_GroupJoin_with_a_count_still_works));
        using var db = Seed(customers, orders, loggerFactory: null);

        var result = db.Customers.GroupJoin(db.Orders, c => c.Id, o => o.CustomerId, (c, g) => new { c.Id, N = g.Count() })
            .OrderBy(r => r.Id).ToList();

        Assert.Equal(["A:2", "B:1"], result.Select(r => $"{r.Id}:{r.N}").ToArray());
    }

    // The scanner must still stage what a read of the correlation needs. A second navigation to the same target type is read through a
    // keyed array of its own; an Include beside a read of the same navigation, or of another one, must not lose that array.
    [Fact]
    public void Two_collection_navigations_to_the_same_target_can_both_be_counted()
    {
        var (customers, orders) = Names(nameof(Two_collection_navigations_to_the_same_target_can_both_be_counted));
        using var db = Seed(customers, orders, loggerFactory: null);

        var result = db.Customers.OrderBy(c => c.Id).Select(c => new { c.Id, A = c.Orders.Count(), B = c.ArchivedOrders.Count() }).ToList();

        Assert.Equal(["A:2:1", "B:1:0"], result.Select(r => $"{r.Id}:{r.A}:{r.B}").ToArray());
    }

    [Fact]
    public void Include_beside_a_count_predicate_over_the_same_navigation()
    {
        var (customers, orders) = Names(nameof(Include_beside_a_count_predicate_over_the_same_navigation));
        using var db = Seed(customers, orders, loggerFactory: null);

        var result = db.Customers.Include(c => c.Orders).Where(c => c.Orders.Count() > 1).ToList();

        var customer = Assert.Single(result);
        Assert.Equal("A", customer.Id);
        Assert.Equal(2, customer.Orders.Count);
    }

    [Fact]
    public void Include_of_one_navigation_beside_a_count_predicate_over_another()
    {
        var (customers, orders) = Names(nameof(Include_of_one_navigation_beside_a_count_predicate_over_another));
        using var db = Seed(customers, orders, loggerFactory: null);

        var result = db.Customers.Include(c => c.Orders).Where(c => c.ArchivedOrders.Count() > 0).ToList();

        var customer = Assert.Single(result);
        Assert.Equal("A", customer.Id);
        Assert.Equal(2, customer.Orders.Count);
    }

    [Fact]
    public void Include_beside_an_Any_predicate_over_the_same_navigation()
    {
        var (customers, orders) = Names(nameof(Include_beside_an_Any_predicate_over_the_same_navigation));
        using var db = Seed(customers, orders, loggerFactory: null);

        var result = db.Customers.Include(c => c.Orders).Where(c => c.Orders.Any(o => o.Id > 2)).ToList();

        var customer = Assert.Single(result);
        Assert.Equal("B", customer.Id);
    }

    private static int CountOf(string text, string value)
    {
        var count = 0;
        for (var i = text.IndexOf(value, StringComparison.Ordinal); i >= 0; i = text.IndexOf(value, i + value.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }

    private static (string Customers, string Orders) Names(string test)
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        return (
            TemporaryDatabaseFixtureBase.CreateCollectionName(test) + "C" + suffix,
            TemporaryDatabaseFixtureBase.CreateCollectionName(test) + "O" + suffix);
    }

    private BridgeContext Seed(string customers, string orders, Microsoft.Extensions.Logging.ILoggerFactory? loggerFactory)
    {
        using (var seed = Create(customers, orders, loggerFactory: null))
        {
            seed.Customers.AddRange(new BridgeCustomer { Id = "A" }, new BridgeCustomer { Id = "B" });
            seed.Orders.AddRange(
                new BridgeOrder { Id = 1, CustomerId = "A" },
                new BridgeOrder { Id = 2, CustomerId = "A" },
                new BridgeOrder { Id = 3, CustomerId = "B", ArchivedCustomerId = "A" });
            seed.SaveChanges();
        }

        return Create(customers, orders, loggerFactory);
    }

    private BridgeContext Create(string customers, string orders, Microsoft.Extensions.Logging.ILoggerFactory? loggerFactory)
    {
        var builder = new DbContextOptionsBuilder<BridgeContext>()
            .UseMongoDB(
                database.Client, database.MongoDatabase.DatabaseNamespace.DatabaseName,
                o => o.UseQueryProvider(MongoQueryProvider.DriverLinq))
            .ReplaceService<IModelCacheKeyFactory, IgnoreCacheKeyFactory>()
            .ConfigureWarnings(x => x.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning));

        if (loggerFactory is not null)
        {
            builder.UseLoggerFactory(loggerFactory).EnableSensitiveDataLogging();
        }

        return new BridgeContext(builder.Options, customers, orders);
    }

    private sealed class BridgeCustomer
    {
        public string Id { get; set; } = null!;
        public List<BridgeOrder> Orders { get; set; } = [];
        public List<BridgeOrder> ArchivedOrders { get; set; } = [];
    }

    private sealed class BridgeOrder
    {
        public int Id { get; set; }
        public string CustomerId { get; set; } = null!;
        public BridgeCustomer? Customer { get; set; }
        public string? ArchivedCustomerId { get; set; }
        public BridgeCustomer? ArchivedCustomer { get; set; }
    }

    private sealed class BridgeContext(DbContextOptions options, string customers, string orders) : DbContext(options)
    {
        public DbSet<BridgeCustomer> Customers { get; set; } = null!;
        public DbSet<BridgeOrder> Orders { get; set; } = null!;

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<BridgeCustomer>(b =>
            {
                b.ToCollection(customers);
                b.HasMany(c => c.Orders).WithOne(o => o.Customer).HasForeignKey(o => o.CustomerId);
                b.HasMany(c => c.ArchivedOrders).WithOne(o => o.ArchivedCustomer).HasForeignKey(o => o.ArchivedCustomerId);
            });
            modelBuilder.Entity<BridgeOrder>().ToCollection(orders);
        }
    }
}
