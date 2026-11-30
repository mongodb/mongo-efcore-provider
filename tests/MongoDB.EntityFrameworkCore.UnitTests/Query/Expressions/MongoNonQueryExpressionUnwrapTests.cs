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

#if !EF8

using System.Linq;
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using MongoDB.Bson;
using MongoDB.EntityFrameworkCore.Query.Expressions;
using Xunit;

namespace MongoDB.EntityFrameworkCore.UnitTests.Query.Expressions;

public static class MongoNonQueryExpressionUnwrapTests
{
    private class Product
    {
        public ObjectId _id { get; set; }
        public string Name { get; set; } = null!;
    }

    // Duplicated (rather than shared with the sibling MongoNonQueryExpressionTests) to avoid widening that
    // class's private nested type to internal just for this one test.
    private class NonQueryDbContext : DbContext
    {
        public DbSet<Product> Products { get; set; }

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder
                .UseMongoDB("mongodb://localhost:27017", "UnitTests")
                .ConfigureWarnings(x => x.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning));
    }

    private static IQueryable<Product> Source => new Product[0].AsQueryable();

    [Fact]
    public static void Unwraps_ExecuteDelete_returning_the_source_chain()
    {
        var chain = Source.Where(p => p.Name == "x");
        var captured = Expression.Call(
            typeof(EntityFrameworkQueryableExtensions)
                .GetMethod(nameof(EntityFrameworkQueryableExtensions.ExecuteDelete))!
                .MakeGenericMethod(typeof(Product)),
            chain.Expression);

        var actual = MongoNonQueryExpression.UnwrapBulkOperator(captured);

        Assert.Same(chain.Expression, actual);
    }

    [Fact]
    public static void Returns_expression_unchanged_when_not_a_bulk_operator()
    {
        var chain = Source.Where(p => p.Name == "x");

        var actual = MongoNonQueryExpression.UnwrapBulkOperator(chain.Expression);

        Assert.Same(chain.Expression, actual);
    }

    [Fact]
    public static void Does_not_unwrap_a_non_bulk_EntityFrameworkQueryableExtensions_call()
    {
        // AsNoTracking is declared on EntityFrameworkQueryableExtensions but is not a bulk operator.
        // Unwrapping it would silently discard it from the chain the classifier walks.
        var chain = Source.Where(p => p.Name == "x");
        var captured = Expression.Call(
            typeof(EntityFrameworkQueryableExtensions)
                .GetMethod(nameof(EntityFrameworkQueryableExtensions.AsNoTracking))!
                .MakeGenericMethod(typeof(Product)),
            chain.Expression);

        var actual = MongoNonQueryExpression.UnwrapBulkOperator(captured);

        Assert.Same(captured, actual);
    }

    [Fact]
    public static void Returns_null_for_null()
        => Assert.Null(MongoNonQueryExpression.UnwrapBulkOperator(null));

    [Fact]
    public static void VisitChildren_returns_the_same_node()
    {
        using var db = new NonQueryDbContext();
        var node = new MongoNonQueryExpression(new MongoQueryExpression(db.Model.GetEntityTypes().First()));

        var actual = new NoOpVisitor().Visit(node);

        Assert.Same(node, actual);
    }

    private sealed class NoOpVisitor : ExpressionVisitor;
}

#endif
