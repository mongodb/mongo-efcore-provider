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

using System.Diagnostics;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.Driver.Search;
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.Storage;

namespace MongoDB.EntityFrameworkCore.UnitTests.Storage;

// A real server decides when an index is ready, so these use a fake index manager to control the status.
public class MongoDatabaseCreatorIndexWaitTests
{
    class Item
    {
        public ObjectId Id { get; set; }
        public float[] Vec { get; set; }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Wait_throws_when_an_index_is_not_ready_at_the_timeout(bool async)
    {
        using var db = CreateContext();
        var creator = CreateCreator(db, () => "BUILDING");

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Wait(creator, async, TimeSpan.FromTicks(1)));

        Assert.StartsWith("Index creation timed out.", exception.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Wait_checks_the_status_again_at_the_deadline(bool async)
    {
        using var db = CreateContext();
        var elapsed = Stopwatch.StartNew();
        // Ready only late in the wait, after the last of the doubling delays that fits within the timeout.
        var creator = CreateCreator(db, () => elapsed.ElapsedMilliseconds >= 900 ? "READY" : "BUILDING");

        await Wait(creator, async, TimeSpan.FromSeconds(1));
    }

    private static async Task Wait(MongoDatabaseCreator creator, bool async, TimeSpan timeout)
    {
        if (async)
        {
            await creator.WaitForVectorIndexesAsync(timeout);
        }
        else
        {
            creator.WaitForVectorIndexes(timeout);
        }
    }

    private static SingleEntityDbContext<Item> CreateContext()
        => SingleEntityDbContext.Create<Item>(mb => mb.Entity<Item>()
            .HasIndex(i => i.Vec).IsVectorIndex(VectorSimilarity.Cosine, 2));

    private static MongoDatabaseCreator CreateCreator(DbContext db, Func<string> status)
    {
        var indexManager = Fake<IMongoSearchIndexManager>(method => method switch
        {
            nameof(IMongoSearchIndexManager.List) => Cursor(status()),
            nameof(IMongoSearchIndexManager.ListAsync) => Task.FromResult(Cursor(status())),
            _ => throw new NotSupportedException(method)
        });
        var collection = Fake<IMongoCollection<BsonDocument>>(_ => indexManager);
        var database = Fake<IMongoDatabase>(_ => collection);
        var client = Fake<IMongoClientWrapper>(_ => database);

        return new MongoDatabaseCreator(
            client,
            db.GetService<IDesignTimeModel>(),
            null!,
            null!,
            db.GetService<IDiagnosticsLogger<DbLoggerCategory.Database>>());
    }

    private static IAsyncCursor<BsonDocument> Cursor(string status)
        => new SingleBatchCursor(new BsonDocument { { "type", "vectorSearch" }, { "status", status } });

    private static T Fake<T>(Func<string, object> handler) where T : class
    {
        var proxy = DispatchProxy.Create<T, FakeProxy>();
        ((FakeProxy)(object)proxy).Handler = handler;
        return proxy;
    }

    public class FakeProxy : DispatchProxy
    {
        public Func<string, object> Handler { get; set; } = null!;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
            => Handler(targetMethod!.Name.Replace("get_", ""));
    }

    private sealed class SingleBatchCursor(BsonDocument document) : IAsyncCursor<BsonDocument>
    {
        private bool _moved;

        public IEnumerable<BsonDocument> Current => [document];

        public bool MoveNext(CancellationToken cancellationToken = default)
            => !_moved && (_moved = true);

        public Task<bool> MoveNextAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(MoveNext(cancellationToken));

        public void Dispose()
        {
        }
    }
}
