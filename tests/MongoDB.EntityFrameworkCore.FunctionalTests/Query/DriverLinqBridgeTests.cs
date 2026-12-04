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
        using var db = Seed(customers, orders, loggerFactory: null);

        var query = from x in db.Orders
                .GroupBy(o => o.CustomerId)
                .Where(g => g.Count() > 1)
                .Select(g => new { CustomerId = g.Key, LastOrderId = g.Max(o => o.Id) })
            join c in db.Customers on x.CustomerId equals c.Id
            join o in db.Orders on x.LastOrderId equals o.Id
            select new { c, o };

        Assert.Throws<InvalidOperationException>(() => query.ToList());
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
                new BridgeOrder { Id = 3, CustomerId = "B" });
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
    }

    private sealed class BridgeOrder
    {
        public int Id { get; set; }
        public string CustomerId { get; set; } = null!;
        public BridgeCustomer? Customer { get; set; }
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
            });
            modelBuilder.Entity<BridgeOrder>().ToCollection(orders);
        }
    }
}
