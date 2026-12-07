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

using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using MongoDB.Bson;
using MongoDB.EntityFrameworkCore.Infrastructure;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Query;

/// <summary>
/// A closed <c>Where</c> over a local collection that is the source of <c>Contains</c> is folded into a plain collection
/// (<c>LocalCollectionFilterFoldingVisitor</c>). The filter must run per execution for every kind of source: a closed
/// predicate can still call user code that reads mutable state, and a compile-time fold would bake the first answer into
/// the cached plan. Clock-reading predicates are covered in <see cref="NonDeterministicFunctionTests"/>.
/// </summary>
/// <remarks>
/// The tests share the static <see cref="Policy"/>; tests in one class never run in parallel with each other, and no other
/// class touches it.
/// </remarks>
public class LocalCollectionFilterFoldingTests(TemporaryDatabaseFixture database)
    : IClassFixture<TemporaryDatabaseFixture>
{
    public class Row
    {
        public ObjectId Id { get; set; }
        public int Foo { get; set; }
        public string Region { get; set; } = null!;
    }

    public static class Policy
    {
        public static HashSet<string> Allowed = [];
        public static bool IsAllowed(string region) => Allowed.Contains(region);
    }

    public enum Source
    {
        InlineLiteral,
        Captured,
        ExpressionConstant
    }

    private (SingleEntityDbContext<Row> Db, Func<int> Compilations) CreateContext(MongoQueryProvider mode, string name)
    {
        var collection = database.CreateCollection<Row>(name);
        collection.InsertMany(
        [
            new Row { Id = ObjectId.GenerateNewId(), Foo = 1, Region = "WA" },
            new Row { Id = ObjectId.GenerateNewId(), Foo = 2, Region = "OR" },
            new Row { Id = ObjectId.GenerateNewId(), Foo = 3, Region = "CA" },
        ]);
        var compilations = 0;
        var db = SingleEntityDbContext.Create(collection, optionsBuilderAction: b =>
        {
            b.ConfigureWarnings(w => w.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning));
            new MongoDbContextOptionsBuilder(b).UseQueryProvider(mode);
            b.LogTo(_ => compilations++, [CoreEventId.QueryCompilationStarting]);
        });
        return (db, () => compilations);
    }

    private static List<int> Run(IQueryable<Row> query)
        => query.OrderBy(r => r.Foo).Select(r => r.Foo).ToList();

    // Each shape reaches the visitor as a different source node: a ConstantExpression (EF leaves an inline array of
    // literals constant), a query parameter, and a ConstantExpression built directly (as expression-built queries do).
    private static List<int> PolicyFiltered(SingleEntityDbContext<Row> db, Source source)
    {
        switch (source)
        {
            case Source.InlineLiteral:
                return Run(db.Entities.Where(r => new[] { "WA", "OR" }.Where(e => Policy.IsAllowed(e)).Contains(r.Region)));
            case Source.Captured:
                string[] regions = ["WA", "OR"];
                return Run(db.Entities.Where(r => regions.Where(e => Policy.IsAllowed(e)).Contains(r.Region)));
            case Source.ExpressionConstant:
                var row = Expression.Parameter(typeof(Row), "r");
                Expression<Func<string, bool>> predicate = e => Policy.IsAllowed(e);
                var where = Expression.Call(
                    typeof(Enumerable), nameof(Enumerable.Where), [typeof(string)],
                    Expression.Constant(new[] { "WA", "OR" }), predicate);
                var contains = Expression.Call(
                    typeof(Enumerable), nameof(Enumerable.Contains), [typeof(string)],
                    where, Expression.Property(row, nameof(Row.Region)));
                return Run(db.Entities.Where(Expression.Lambda<Func<Row, bool>>(contains, row)));
            default:
                throw new ArgumentOutOfRangeException(nameof(source));
        }
    }

    [Theory]
    [InlineData(MongoQueryProvider.Native, Source.InlineLiteral)]
    [InlineData(MongoQueryProvider.Native, Source.Captured)]
    [InlineData(MongoQueryProvider.Native, Source.ExpressionConstant)]
    [InlineData(MongoQueryProvider.NativeOnly, Source.InlineLiteral)]
    [InlineData(MongoQueryProvider.NativeOnly, Source.Captured)]
    [InlineData(MongoQueryProvider.NativeOnly, Source.ExpressionConstant)]
    [InlineData(MongoQueryProvider.DriverLinq, Source.InlineLiteral)]
    [InlineData(MongoQueryProvider.DriverLinq, Source.Captured)]
    [InlineData(MongoQueryProvider.DriverLinq, Source.ExpressionConstant)]
    public void Filter_calling_user_code_over_mutable_state_is_evaluated_per_execution(MongoQueryProvider mode, Source source)
    {
        var (db, compilations) = CreateContext(mode, $"uc_{source}_{mode}");
        using (db)
        {
            Policy.Allowed = ["WA"];
            Assert.Equal([1], PolicyFiltered(db, source));

            // a filter folded at compile time keeps answering [1]
            Policy.Allowed = ["WA", "OR"];
            Assert.Equal([1, 2], PolicyFiltered(db, source));

            Policy.Allowed = [];
            Assert.Empty(PolicyFiltered(db, source));

            // one plan, re-filtered on each execution
            Assert.Equal(1, compilations());
        }
    }

    [Theory, InlineData(MongoQueryProvider.Native), InlineData(MongoQueryProvider.NativeOnly), InlineData(MongoQueryProvider.DriverLinq)]
    public void Filter_over_a_constant_collection_selects_the_matching_rows(MongoQueryProvider mode)
    {
        var (db, _) = CreateContext(mode, $"cf_{mode}");
        using (db)
        {
            Assert.Equal([1, 3], Run(db.Entities.Where(r => new[] { "WA", "OR", "CA" }.Where(e => e != "OR").Contains(r.Region))));
        }
    }

    [Theory, InlineData(MongoQueryProvider.Native), InlineData(MongoQueryProvider.NativeOnly), InlineData(MongoQueryProvider.DriverLinq)]
    public void Filter_over_a_constant_collection_that_removes_everything_matches_nothing(MongoQueryProvider mode)
    {
        var (db, _) = CreateContext(mode, $"ce_{mode}");
        using (db)
        {
            Assert.Empty(Run(db.Entities.Where(r => new[] { "WA", "OR" }.Where(e => e == "nope").Contains(r.Region))));
        }
    }

    [Theory, InlineData(MongoQueryProvider.Native), InlineData(MongoQueryProvider.NativeOnly), InlineData(MongoQueryProvider.DriverLinq)]
    public void Negated_filter_over_a_constant_collection_selects_the_other_rows(MongoQueryProvider mode)
    {
        var (db, _) = CreateContext(mode, $"cn_{mode}");
        using (db)
        {
            Assert.Equal([2], Run(db.Entities.Where(r => !new[] { "WA", "OR", "CA" }.Where(e => e != "OR").Contains(r.Region))));
        }
    }
}
