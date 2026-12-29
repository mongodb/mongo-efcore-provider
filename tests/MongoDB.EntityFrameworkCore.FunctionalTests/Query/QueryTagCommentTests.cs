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
using System.Collections.Concurrent;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.Driver.Core.Events;
using MongoDB.EntityFrameworkCore.FunctionalTests.Utilities;
using MongoDB.EntityFrameworkCore.Infrastructure;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Query;

/// <summary>
/// <c>TagWith</c> tags reach the server as the <c>comment</c> of the <c>aggregate</c> command (EF-153), checked on the
/// command the driver sends rather than on the log, under every query provider.
/// </summary>
public class QueryTagCommentTests(TemporaryDatabaseFixture database) : IClassFixture<TemporaryDatabaseFixture>
{
    public class Row
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
    }

    public static TheoryData<MongoQueryProvider, string> Cases()
    {
        var data = new TheoryData<MongoQueryProvider, string>();
        foreach (var mode in new[] { MongoQueryProvider.DriverLinq, MongoQueryProvider.Native, MongoQueryProvider.NativeOnly })
        {
            foreach (var shape in new[]
                     {
                         "enumerable", "enumerable_async", "first", "first_async", "count", "count_async", "transaction",
                         "transaction_async", "multiple_tags", "line_endings", "untagged"
                     })
            {
                data.Add(mode, shape);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task Tags_are_sent_as_the_aggregate_comment(MongoQueryProvider mode, string shape)
    {
        var (collection, comments) = Seed(nameof(Tags_are_sent_as_the_aggregate_comment) + mode + shape);
        using var db = SingleEntityDbContext.Create(
            collection,
            (Action<ModelBuilder>?)null,
            optionsBuilderAction: b =>
            {
                b.ConfigureWarnings(w => w.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning));
                new MongoDbContextOptionsBuilder(b).UseQueryProvider(mode);
            });
        var tagged = db.Entities.AsNoTracking().TagWith("orders report");

        string? expected = "orders report";
        switch (shape)
        {
            case "enumerable":
                Assert.Equal([1, 2], tagged.OrderBy(r => r.Id).Select(r => r.Id).ToList());
                break;
            case "enumerable_async":
                Assert.Equal([1, 2], await tagged.OrderBy(r => r.Id).Select(r => r.Id).ToListAsync());
                break;
            case "first":
                Assert.Equal(1, tagged.OrderBy(r => r.Id).First().Id);
                break;
            case "first_async":
                Assert.Equal(1, (await tagged.OrderBy(r => r.Id).FirstAsync()).Id);
                break;
            case "count":
                Assert.Equal(2, tagged.Count());
                break;
            case "count_async":
                Assert.Equal(2, await tagged.CountAsync());
                break;
            case "transaction":
            {
                using var transaction = db.Database.BeginTransaction();
                Assert.Equal(2, tagged.Count(r => r.Id > 0));
                transaction.Commit();
                break;
            }
            case "transaction_async":
            {
                await using var transaction = await db.Database.BeginTransactionAsync();
                Assert.Equal(2, await tagged.CountAsync(r => r.Id > 0));
                await transaction.CommitAsync();
                break;
            }
            case "multiple_tags":
                Assert.Equal(2, tagged.TagWith("second\nline").Count());
                expected = "orders report\n\nsecond\nline";
                break;
            case "line_endings":
                Assert.Equal(2, db.Entities.AsNoTracking().TagWith("a\r\nb\rc").Count());
                expected = "a\nb\nc";
                break;
            default:
                Assert.Equal(2, db.Entities.AsNoTracking().Count());
                expected = null;
                break;
        }

        var comment = Assert.Single(comments);
        Assert.Equal(expected, comment?.AsString);
    }

    // Each aggregate the driver sends on the test's collection, with its comment (null when it has none).
    private (IMongoCollection<Row> Collection, ConcurrentQueue<BsonValue?> Comments) Seed(string testName)
    {
        var name = TemporaryDatabaseFixtureBase.CreateCollectionName(testName) + Guid.NewGuid().ToString("N")[..8];
        var comments = new ConcurrentQueue<BsonValue?>();
        var settings = database.Client.Settings.Clone();
        settings.ClusterConfigurator = b => b.Subscribe<CommandStartedEvent>(e =>
        {
            if (e.CommandName == "aggregate" && e.Command["aggregate"] == name)
            {
                comments.Enqueue(e.Command.TryGetValue("comment", out var comment) ? comment : null);
            }
        });

        var collection = new MongoClient(settings).GetDatabase(database.MongoDatabase.DatabaseNamespace.DatabaseName).GetCollection<Row>(name);
        database.MongoDatabase.GetCollection<Row>(name).InsertMany([new Row { Id = 1, Name = "a" }, new Row { Id = 2, Name = "b" }]);
        return (collection, comments);
    }
}
