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

using System.Runtime.CompilerServices;
using System.Transactions;
using Microsoft.EntityFrameworkCore;
using MongoDB.EntityFrameworkCore.Storage;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Infrastructure;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.EntityFrameworkCore.Diagnostics;
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.Metadata;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Storage;

public class TransactionTests(TemporaryDatabaseFixture database)
    : IClassFixture<TemporaryDatabaseFixture>
{
    class SimpleEntity
    {
        public ObjectId _id { get; set; }
        public string name { get; set; }
    }

    [Fact]
    public void Explicit_transactions_can_be_used_around_SaveChanges()
    {
        var collection = database.CreateCollection<SimpleEntity>();

        using (var db = SingleEntityDbContext.Create(collection))
        {
            db.Entities.Add(new SimpleEntity { name = "test" });
            db.SaveChanges();
        }

        using (var db = SingleEntityDbContext.Create(collection))
        {
            db.Database.BeginTransaction();
            var entity = db.Entities.First();
            entity.name = "updated";
            db.SaveChanges();
            db.Database.CommitTransaction();
        }

        using (var db = SingleEntityDbContext.Create(collection))
        {
            var entity = db.Entities.First();
            Assert.Equal("updated", entity.name);
        }
    }

    [Fact]
    public async Task Explicit_transactions_can_be_used_around_SaveChangesAsync()
    {
        var collection = database.CreateCollection<SimpleEntity>();

        await using (var db = SingleEntityDbContext.Create(collection))
        {
            await db.Entities.AddAsync(new SimpleEntity { name = "test" });
            await db.SaveChangesAsync();
        }

        await using (var db = SingleEntityDbContext.Create(collection))
        {
            await db.Database.BeginTransactionAsync();
            var entity = await db.Entities.FirstOrDefaultAsync();
            entity!.name = "updated";
            await db.SaveChangesAsync();
            await db.Database.CommitTransactionAsync();
        }

        await using (var db = SingleEntityDbContext.Create(collection))
        {
            var entity = await db.Entities.FirstOrDefaultAsync();
            Assert.Equal("updated", entity!.name);
        }
    }

    [Fact]
    public void Explicit_transactions_with_TransactionOptions_can_be_used_around_SaveChanges()
    {
        var collection = database.CreateCollection<SimpleEntity>();
        var (loggerFactory, spyLogger) = SpyLoggerProvider.Create();

        using (var db = SingleEntityDbContext.Create(collection))
        {
            db.Entities.Add(new SimpleEntity { name = "test" });
            db.SaveChanges();
        }

        using (var db = SingleEntityDbContext.Create(collection, loggerFactory))
        {
            var options = new Driver.TransactionOptions(readConcern: new Optional<ReadConcern>(ReadConcern.Majority));
            using var transaction = db.Database.BeginTransaction(options);
            var entity = db.Entities.First();
            entity.name = "updated";
            db.SaveChanges();
            transaction.Commit();
        }

        // Verify logging including read concern
        var beginTransactionMessage = spyLogger.GetLogMessageByEventId(MongoEventId.TransactionStarting);
        Assert.Contains("Beginning transaction", beginTransactionMessage);
        Assert.Contains(" ReadConcern '{ \"level\" : \"majority\" }'", beginTransactionMessage);
        Assert.Contains("Began transaction", spyLogger.GetLogMessageByEventId(MongoEventId.TransactionStarted));
        Assert.Contains("Committing transaction.", spyLogger.GetLogMessageByEventId(MongoEventId.TransactionCommitting));
        Assert.Contains("Committed transaction.", spyLogger.GetLogMessageByEventId(MongoEventId.TransactionCommitted));

        using (var db = SingleEntityDbContext.Create(collection))
        {
            var entity = db.Entities.First();
            Assert.Equal("updated", entity.name);
        }
    }

    [Fact]
    public async Task Explicit_transactions_with_TransactionOptions_can_be_used_around_SaveChangesAsync()
    {
        var collection = database.CreateCollection<SimpleEntity>();
        var (loggerFactory, spyLogger) = SpyLoggerProvider.Create();

        await using (var db = SingleEntityDbContext.Create(collection))
        {
            await db.Entities.AddAsync(new SimpleEntity { name = "test" });
            await db.SaveChangesAsync();
        }

        await using (var db = SingleEntityDbContext.Create(collection, loggerFactory))
        {
            var options = new Driver.TransactionOptions(readConcern: new Optional<ReadConcern>(ReadConcern.Majority));
            var transaction = await db.Database.BeginTransactionAsync(options);
            var entity = await db.Entities.FirstOrDefaultAsync();
            entity!.name = "updated";
            await db.SaveChangesAsync();
            await transaction.CommitAsync();
        }

        // Verify logging including read concern
        var beginTransactionMessage = spyLogger.GetLogMessageByEventId(MongoEventId.TransactionStarting);
        Assert.Contains("Beginning transaction", beginTransactionMessage);
        Assert.Contains(" ReadConcern '{ \"level\" : \"majority\" }'", beginTransactionMessage);
        Assert.Contains("Began transaction", spyLogger.GetLogMessageByEventId(MongoEventId.TransactionStarted));
        Assert.Contains("Committing transaction.", spyLogger.GetLogMessageByEventId(MongoEventId.TransactionCommitting));
        Assert.Contains("Committed transaction.", spyLogger.GetLogMessageByEventId(MongoEventId.TransactionCommitted));

        await using (var db = SingleEntityDbContext.Create(collection))
        {
            var entity = await db.Entities.FirstOrDefaultAsync();
            Assert.Equal("updated", entity!.name);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Explicit_transactions_with_manual_accept_changes_are_supported(bool shouldSucceed)
    {
        var collection = database.CreateCollection<SimpleEntity>(values: [shouldSucceed]);

        using var db = SingleEntityDbContext.Create(collection);
        var transaction = db.Database.BeginTransaction();
        var entity = new SimpleEntity { name = "test" };
        db.Entities.Add(entity);
        db.SaveChanges(false);

        if (shouldSucceed)
        {
            transaction.Commit();
            db.ChangeTracker.AcceptAllChanges();
            using var dbCheck = SingleEntityDbContext.Create(collection);
            Assert.Equal("test", Assert.Single(db.Entities).name);
        }
        else
        {
            transaction.Rollback();
            using var dbCheck = SingleEntityDbContext.Create(collection);
            Assert.Empty(db.Entities);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Explicit_transactions_with_manual_accept_changes_are_supported_async(bool shouldSucceed)
    {
        var collection = database.CreateCollection<SimpleEntity>(values: [shouldSucceed]);

        await using var db = SingleEntityDbContext.Create(collection);
        var transaction = await db.Database.BeginTransactionAsync();
        var entity = new SimpleEntity { name = "test" };
        db.Entities.Add(entity);
        await db.SaveChangesAsync(false);

        if (shouldSucceed)
        {
            await transaction.CommitAsync();
            db.ChangeTracker.AcceptAllChanges();
            await using var dbCheck = SingleEntityDbContext.Create(collection);
            Assert.Equal("test", Assert.Single(db.Entities).name);
        }
        else
        {
            await transaction.RollbackAsync();
            await using var dbCheck = SingleEntityDbContext.Create(collection);
            Assert.Empty(db.Entities);
        }
    }

    [Fact]
    public void Implicit_transactions_are_used_for_multiple_root_operations_and_rollback_on_error()
    {
        var collection = database.CreateCollection<SimpleEntity>();

        // Pre-insert a conflicting document to cause duplicate key on the second insert
        var conflictingId = ObjectId.GenerateNewId();
        collection.InsertOne(new SimpleEntity { _id = conflictingId, name = "existing" });

        // Ensure implicit transactions are enabled when needed (default is WhenNeeded)
        using (var db = SingleEntityDbContext.Create(collection))
        {
            db.Database.AutoTransactionBehavior = AutoTransactionBehavior.WhenNeeded;

            db.Entities.AddRange(
                new SimpleEntity { _id = ObjectId.GenerateNewId(), name = "ok-1" }, // will succeed if executed alone
                new SimpleEntity { _id = conflictingId, name = "dup-key-should-fail" }); // will throw duplicate key

            // SaveChanges should throw and roll back the successful first insert due to implicit transaction
            Assert.ThrowsAny<Exception>(() => db.SaveChanges());
        }

        // Only the original pre-insert should remain; the attempted batch should be fully rolled back
        using (var dbCheck = SingleEntityDbContext.Create(collection))
        {
            var all = dbCheck.Entities.ToList();
            Assert.Single(all);
            Assert.Equal("existing", all[0].name);
        }
    }

    [Fact]
    public async Task Implicit_transactions_are_used_for_multiple_root_operations_and_rollback_on_error_async()
    {
        var collection = database.CreateCollection<SimpleEntity>();

        var conflictingId = ObjectId.GenerateNewId();
        await collection.InsertOneAsync(new SimpleEntity { _id = conflictingId, name = "existing" });

        await using (var db = SingleEntityDbContext.Create(collection))
        {
            db.Database.AutoTransactionBehavior = AutoTransactionBehavior.WhenNeeded;

            await db.Entities.AddRangeAsync(
                new SimpleEntity { _id = ObjectId.GenerateNewId(), name = "ok-1" },
                new SimpleEntity { _id = conflictingId, name = "dup-key-should-fail" });

            await Assert.ThrowsAnyAsync<Exception>(async () => await db.SaveChangesAsync());
        }

        await using (var dbCheck = SingleEntityDbContext.Create(collection))
        {
            var all = await dbCheck.Entities.ToListAsync();
            Assert.Single(all);
            Assert.Equal("existing", all[0].name);
        }
    }

    [Fact]
    public void Ambient_TransactionScope_blocks_begin_explicit_transaction()
    {
        var collection = database.CreateCollection<SimpleEntity>();

        using var db = SingleEntityDbContext.Create(collection);
        using var scope = new TransactionScope(TransactionScopeOption.Required, TransactionScopeAsyncFlowOption.Enabled);

        var ex = Assert.Throws<InvalidOperationException>(() => db.Database.BeginTransaction());
        Assert.Contains("ambient transaction", ex.Message, StringComparison.OrdinalIgnoreCase);

        scope.Complete();
    }

    // Each AutoTransactionBehavior variant gets its own collection (named from the calling test plus the behavior)
    // so variants never share data, and the context has the behavior applied.
    private (IMongoCollection<SimpleEntity> Collection, SingleEntityDbContext<SimpleEntity> Db) CreateDb(
        AutoTransactionBehavior behavior, [CallerMemberName] string? name = null)
    {
        var collection = database.CreateCollection<SimpleEntity>(name, behavior);
        var db = SingleEntityDbContext.Create(collection);
        db.Database.AutoTransactionBehavior = behavior;
        return (collection, db);
    }

    [Theory]
    [InlineData(AutoTransactionBehavior.Always)]
    [InlineData(AutoTransactionBehavior.WhenNeeded)]
    [InlineData(AutoTransactionBehavior.Never)]
    public void Ambient_TransactionScope_blocks_SaveChanges(AutoTransactionBehavior behavior)
    {
        var (collection, db) = CreateDb(behavior);
        using var _ = db;
        db.Entities.Add(new SimpleEntity { name = "ambient" });

        using (new TransactionScope(TransactionScopeOption.Required, TransactionScopeAsyncFlowOption.Enabled))
        {
            var ex = Assert.Throws<NotSupportedException>(() => db.SaveChanges());
            Assert.Contains("does not support ambient transactions", ex.Message);
        }

        Assert.Empty(collection.AsQueryable().ToList());
    }

    [Theory]
    [InlineData(AutoTransactionBehavior.Always)]
    [InlineData(AutoTransactionBehavior.WhenNeeded)]
    [InlineData(AutoTransactionBehavior.Never)]
    public async Task Ambient_TransactionScope_blocks_SaveChangesAsync(AutoTransactionBehavior behavior)
    {
        var (collection, db) = CreateDb(behavior);
        await using var _ = db;
        db.Entities.Add(new SimpleEntity { name = "ambient" });

        using (new TransactionScope(TransactionScopeOption.Required, TransactionScopeAsyncFlowOption.Enabled))
        {
            var ex = await Assert.ThrowsAsync<NotSupportedException>(() => db.SaveChangesAsync());
            Assert.Contains("does not support ambient transactions", ex.Message);
        }

        Assert.Empty(collection.AsQueryable().ToList());
    }

    [Theory]
    [InlineData(AutoTransactionBehavior.Always)]
    [InlineData(AutoTransactionBehavior.WhenNeeded)]
    [InlineData(AutoTransactionBehavior.Never)]
    public void Suppress_scope_inside_ambient_scope_allows_SaveChanges(AutoTransactionBehavior behavior)
    {
        var (collection, db) = CreateDb(behavior);
        using var _ = db;
        db.Entities.Add(new SimpleEntity { name = "suppressed" });

        using (new TransactionScope(TransactionScopeOption.Required, TransactionScopeAsyncFlowOption.Enabled))
        using (new TransactionScope(TransactionScopeOption.Suppress, TransactionScopeAsyncFlowOption.Enabled))
        {
            Assert.Equal(1, db.SaveChanges());
        }

        Assert.Single(collection.AsQueryable().ToList());
    }

    [Theory]
    [InlineData(AutoTransactionBehavior.Always)]
    [InlineData(AutoTransactionBehavior.WhenNeeded)]
    [InlineData(AutoTransactionBehavior.Never)]
    public void SaveChanges_can_be_retried_after_ambient_scope_ends(AutoTransactionBehavior behavior)
    {
        var (collection, db) = CreateDb(behavior);
        using var _ = db;
        var entity = new SimpleEntity { name = "retry" };
        db.Entities.Add(entity);

        using (new TransactionScope(TransactionScopeOption.Required, TransactionScopeAsyncFlowOption.Enabled))
        {
            Assert.Throws<NotSupportedException>(() => db.SaveChanges());
        }

        Assert.Equal(EntityState.Added, db.Entry(entity).State);
        Assert.Equal(1, db.SaveChanges());
        Assert.Equal(EntityState.Unchanged, db.Entry(entity).State);
        Assert.Single(collection.AsQueryable().ToList());
    }

    [Fact]
    public void SaveChanges_with_no_changes_under_ambient_scope_does_not_throw()
    {
        using var db = SingleEntityDbContext.Create(database.CreateCollection<SimpleEntity>());

        using (new TransactionScope(TransactionScopeOption.Required, TransactionScopeAsyncFlowOption.Enabled))
        {
            // EF does not call the database when nothing changed, so there is nothing to protect.
            Assert.Equal(0, db.SaveChanges());
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Ambient_TransactionScope_blocks_EnsureCreated_before_creating_anything(bool async)
    {
        var fresh = await TemporaryDatabaseFixture.CreateInitializedAsync();
        using var db = SingleEntityDbContext.Create(fresh.MongoDatabase.GetCollection<SimpleEntity>("never_created"));

        using (new TransactionScope(TransactionScopeOption.Required, TransactionScopeAsyncFlowOption.Enabled))
        {
            var ex = async
                ? await Assert.ThrowsAsync<NotSupportedException>(() => db.Database.EnsureCreatedAsync())
                : Assert.Throws<NotSupportedException>(() => db.Database.EnsureCreated());
            Assert.Contains("does not support ambient transactions", ex.Message);
        }

        Assert.Empty(await (await fresh.MongoDatabase.ListCollectionNamesAsync()).ToListAsync());
        Assert.True(async ? await db.Database.EnsureCreatedAsync() : db.Database.EnsureCreated());
    }

#if !EF8
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Ambient_TransactionScope_blocks_ExecuteDelete(bool twoPhase, bool async)
    {
        var collection = database.CreateCollection<SimpleEntity>(values: [twoPhase, async]);
        collection.InsertOne(new SimpleEntity { name = "keep" });

        using var db = SingleEntityDbContext.Create(collection);
        using (new TransactionScope(TransactionScopeOption.Required, TransactionScopeAsyncFlowOption.Enabled))
        {
            // Take makes the plan two-phase (read ids, then delete by id) rather than a single deleteMany.
            var query = twoPhase ? db.Entities.OrderBy(e => e.name).Take(1) : db.Entities.Where(e => e.name == "keep");
            var ex = async
                ? await Assert.ThrowsAsync<NotSupportedException>(() => query.ExecuteDeleteAsync())
                : Assert.Throws<NotSupportedException>(() => query.ExecuteDelete());
            Assert.Contains("does not support ambient transactions", ex.Message);
        }

        Assert.Single(collection.AsQueryable().ToList());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Ambient_TransactionScope_makes_async_bulk_operations_return_a_faulted_task(bool twoPhase)
    {
        var collection = database.CreateCollection<SimpleEntity>(values: [twoPhase]);
        collection.InsertOne(new SimpleEntity { name = "keep" });

        using var db = SingleEntityDbContext.Create(collection);
        using (new TransactionScope(TransactionScopeOption.Required, TransactionScopeAsyncFlowOption.Enabled))
        {
            var query = twoPhase ? db.Entities.OrderBy(e => e.name).Take(1) : db.Entities.Where(e => e.name == "keep");

            // The call itself must not throw: a Task-returning method reports failure through the Task, so
            // callers that start several operations and await them later (Task.WhenAll) see the usual behavior.
            var delete = query.ExecuteDeleteAsync();
            var update = query.ExecuteUpdateAsync(s => s.SetProperty(e => e.name, "changed"));

            await Assert.ThrowsAsync<NotSupportedException>(() => delete);
            await Assert.ThrowsAsync<NotSupportedException>(() => update);
        }

        Assert.Equal("keep", Assert.Single(collection.AsQueryable().ToList()).name);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Ambient_TransactionScope_blocks_ExecuteUpdate(bool twoPhase, bool async)
    {
        var collection = database.CreateCollection<SimpleEntity>(values: [twoPhase, async]);
        collection.InsertOne(new SimpleEntity { name = "keep" });

        using var db = SingleEntityDbContext.Create(collection);
        using (new TransactionScope(TransactionScopeOption.Required, TransactionScopeAsyncFlowOption.Enabled))
        {
            var query = twoPhase ? db.Entities.OrderBy(e => e.name).Take(1) : db.Entities.Where(e => e.name == "keep");
            var ex = async
                ? await Assert.ThrowsAsync<NotSupportedException>(() => query.ExecuteUpdateAsync(s => s.SetProperty(e => e.name, "changed")))
                : Assert.Throws<NotSupportedException>(() => query.ExecuteUpdate(s => s.SetProperty(e => e.name, "changed")));
            Assert.Contains("does not support ambient transactions", ex.Message);
        }

        Assert.Equal("keep", Assert.Single(collection.AsQueryable().ToList()).name);
    }
#endif

    [Fact]
    public async Task Ambient_TransactionScope_blocks_EnsureCreated_when_the_database_already_exists()
    {
        var collection = database.CreateCollection<SimpleEntity>(); // Forces the database to exist
        using var db = SingleEntityDbContext.Create(collection);

        using (new TransactionScope(TransactionScopeOption.Required, TransactionScopeAsyncFlowOption.Enabled))
        {
            Assert.Throws<NotSupportedException>(() => db.Database.EnsureCreated());
            await Assert.ThrowsAsync<NotSupportedException>(() => db.Database.EnsureCreatedAsync());
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Ambient_TransactionScope_blocks_EnsureCreated_with_options(bool async)
    {
        var fresh = await TemporaryDatabaseFixture.CreateInitializedAsync();
        using var db = SingleEntityDbContext.Create(fresh.MongoDatabase.GetCollection<SimpleEntity>("never_created"));
        var options = new MongoDatabaseCreationOptions { CreateMissingCollections = false, CreateMissingIndexes = false };

        using (new TransactionScope(TransactionScopeOption.Required, TransactionScopeAsyncFlowOption.Enabled))
        {
            var ex = async
                ? await Assert.ThrowsAsync<NotSupportedException>(() => db.Database.EnsureCreatedAsync(options))
                : Assert.Throws<NotSupportedException>(() => db.Database.EnsureCreated(options));
            Assert.Contains("does not support ambient transactions", ex.Message);
        }

        Assert.Empty(await (await fresh.MongoDatabase.ListCollectionNamesAsync()).ToListAsync());
    }

    [Fact]
    public void Explicit_transaction_survives_SaveChanges_rejected_by_ambient_scope()
    {
        var collection = database.CreateCollection<SimpleEntity>();

        using var db = SingleEntityDbContext.Create(collection);
        using var transaction = db.Database.BeginTransaction();
        db.Entities.Add(new SimpleEntity { name = "explicit" });

        using (new TransactionScope(TransactionScopeOption.Required, TransactionScopeAsyncFlowOption.Enabled))
        {
            Assert.Throws<NotSupportedException>(() => db.SaveChanges());
        }

        Assert.Equal(1, db.SaveChanges());
        transaction.Commit();
        Assert.Single(collection.AsQueryable().ToList());
    }

    [Fact]
    public void SaveChanges_succeeds_on_a_thread_where_the_scope_does_not_flow()
    {
        var collection = database.CreateCollection<SimpleEntity>();

        using var db = SingleEntityDbContext.Create(collection);
        db.Entities.Add(new SimpleEntity { name = "other-thread" });

        // The guard reads Transaction.Current, which a default (non-async-flow) scope does not carry to another thread.
        using var scope = new TransactionScope();
        var saved = 0;
        Exception? error = null;
        var thread = new System.Threading.Thread(() =>
        {
            try
            {
                saved = db.SaveChanges();
            }
            catch (Exception e)
            {
                error = e;
            }
        });
        thread.Start();
        thread.Join();

        Assert.Null(error);
        Assert.Equal(1, saved);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Ambient_TransactionScope_blocks_EnsureDeleted(bool async)
    {
        var collection = database.CreateCollection<SimpleEntity>(values: [async]);
        collection.InsertOne(new SimpleEntity { name = "keep" });

        using var db = SingleEntityDbContext.Create(collection);
        using (new TransactionScope(TransactionScopeOption.Required, TransactionScopeAsyncFlowOption.Enabled))
        {
            var ex = async
                ? await Assert.ThrowsAsync<NotSupportedException>(() => db.Database.EnsureDeletedAsync())
                : Assert.Throws<NotSupportedException>(() => db.Database.EnsureDeleted());
            Assert.Contains("does not support ambient transactions", ex.Message);
        }

        Assert.Single(collection.AsQueryable().ToList());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Ambient_TransactionScope_blocks_index_creation(bool async)
    {
        var collection = database.CreateCollection<SimpleEntity>(values: [async]);

        using var db = SingleEntityDbContext.Create(collection, modelBuilder => modelBuilder.Entity<SimpleEntity>().HasIndex(e => e.name));
        var creator = db.GetService<IMongoDatabaseCreator>();
        var index = db.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(SimpleEntity))!.GetIndexes().Single();

        // Each of these must fail before touching the server, whether or not the server is Atlas.
        Func<Task>[] operations = async
            ?
            [
                () => creator.CreateMissingIndexesAsync(),
                () => creator.CreateMissingVectorIndexesAsync(),
                () => creator.CreateMissingSearchIndexesAsync(),
                () => creator.CreateIndexAsync(index)
            ]
            :
            [
                () => { creator.CreateMissingIndexes(); return Task.CompletedTask; },
                () => { creator.CreateMissingVectorIndexes(); return Task.CompletedTask; },
                () => { creator.CreateMissingSearchIndexes(); return Task.CompletedTask; },
                () => { creator.CreateIndex(index); return Task.CompletedTask; }
            ];

        using (new TransactionScope(TransactionScopeOption.Required, TransactionScopeAsyncFlowOption.Enabled))
        {
            foreach (var operation in operations)
            {
                var ex = await Assert.ThrowsAsync<NotSupportedException>(operation);
                Assert.Contains("does not support ambient transactions", ex.Message);
            }
        }

        Assert.Equal(["_id_"], collection.Indexes.List().ToList().Select(i => i["name"].AsString));
    }

    [Fact]
    public void Ambient_TransactionScope_does_not_block_waiting_for_indexes()
    {
        using var db = SingleEntityDbContext.Create(database.CreateCollection<SimpleEntity>());
        var creator = db.GetService<IMongoDatabaseCreator>();

        // Waiting only polls the server; it writes nothing, so it has no reason to refuse a scope.
        using (new TransactionScope(TransactionScopeOption.Required, TransactionScopeAsyncFlowOption.Enabled))
        {
            creator.WaitForVectorIndexes(TimeSpan.FromSeconds(1));
            creator.WaitForSearchIndexes(TimeSpan.FromSeconds(1));
        }
    }

    [Fact]
    public void Database_EnlistTransaction_is_not_supported()
    {
        using var db = SingleEntityDbContext.Create(database.CreateCollection<SimpleEntity>());

        using var committable = new CommittableTransaction();
        var ex = Assert.Throws<NotSupportedException>(() => db.Database.EnlistTransaction(committable));
        Assert.Equal("The current provider doesn't support System.Transaction.", ex.Message);
    }

    [Fact]
    public void Nested_explicit_transactions_are_rejected()
    {
        using var db = SingleEntityDbContext.Create(database.CreateCollection<SimpleEntity>());
        using var transaction = db.Database.BeginTransaction();

        var ex = Assert.Throws<InvalidOperationException>(() => db.Database.BeginTransaction());
        Assert.Contains("already in a transaction", ex.Message, StringComparison.OrdinalIgnoreCase);

        transaction.Rollback();
    }

    [Fact]
    public void Multiple_SaveChanges_inside_single_explicit_transaction_are_atomic_until_commit()
    {
        var collection = database.CreateCollection<SimpleEntity>();

        using var db = SingleEntityDbContext.Create(collection);
        using var transaction = db.Database.BeginTransaction();

        db.Entities.Add(new SimpleEntity { name = "first" });
        db.SaveChanges();

        db.Entities.Add(new SimpleEntity { name = "second" });
        db.SaveChanges();

        // Changes should not be visible outside the transaction
        using (var other = SingleEntityDbContext.Create(collection))
        {
            Assert.Empty(other.Entities);
        }

        transaction.Commit();

        using var dbCheck = SingleEntityDbContext.Create(collection);
        var names = dbCheck.Entities.Select(e => e.name).OrderBy(n => n).ToList();
        Assert.Equal(["first", "second"], names);
    }

    [Fact]
    public async Task Multiple_SaveChanges_inside_single_explicit_transaction_are_atomic_until_commit_async()
    {
        var collection = database.CreateCollection<SimpleEntity>();

        await using var db = SingleEntityDbContext.Create(collection);
        await using var transaction = await db.Database.BeginTransactionAsync();

        await db.Entities.AddAsync(new SimpleEntity { name = "first" });
        await db.SaveChangesAsync();

        await db.Entities.AddAsync(new SimpleEntity { name = "second" });
        await db.SaveChangesAsync();

        await using (var other = SingleEntityDbContext.Create(collection))
        {
            Assert.Empty(await other.Entities.ToListAsync());
        }

        await transaction.CommitAsync();

        await using var dbCheck = SingleEntityDbContext.Create(collection);
        var names = (await dbCheck.Entities.Select(e => e.name).ToListAsync()).OrderBy(n => n).ToList();
        Assert.Equal(["first", "second"], names);
    }

    [Fact]
    public void SaveChanges_throw_inside_explicit_transaction_does_not_affect_db_until_commit_and_rollback_discards()
    {
        var collection = database.CreateCollection<SimpleEntity>();

        // Pre-insert to cause duplicate key on second insert inside the transaction
        var conflictingId = ObjectId.GenerateNewId();
        collection.InsertOne(new SimpleEntity { _id = conflictingId, name = "existing" });

        using var db = SingleEntityDbContext.Create(collection);
        using var transaction = db.Database.BeginTransaction();

        db.Entities.AddRange(
            new SimpleEntity { _id = ObjectId.GenerateNewId(), name = "transaction-ok" },
            new SimpleEntity { _id = conflictingId, name = "transaction-dup" });

        // Act: SaveChanges should throw, but nothing should become visible to other contexts yet.
        Assert.ThrowsAny<Exception>(() => db.SaveChanges());

        // The same DbContext (same transaction) can still see its own pending changes if it were to query
        // (MongoDB read-your-own-writes within a transaction). We only assert external visibility here.
        using (var outsider = SingleEntityDbContext.Create(collection))
        {
            var names = outsider.Entities.Select(e => e.name).ToList();
            Assert.Contains("existing", names); // original
            Assert.DoesNotContain("transaction-ok", names); // not visible outside the transaction
            Assert.DoesNotContain("transaction-dup", names);
        }

        // Rollback explicitly; the staged writes should be discarded.
        transaction.Rollback();

        using var check = SingleEntityDbContext.Create(collection);
        var final = check.Entities.Select(e => e.name).OrderBy(n => n).ToList();
        Assert.Equal(["existing"], final);
    }

    [Fact]
    public async Task SaveChangesAsync_throw_inside_explicit_transaction_does_not_affect_db_until_commit_and_rollback_discards()
    {
        var collection = database.CreateCollection<SimpleEntity>();

        var conflictingId = ObjectId.GenerateNewId();
        await collection.InsertOneAsync(new SimpleEntity { _id = conflictingId, name = "existing" });

        await using var db = SingleEntityDbContext.Create(collection);
        await using var transaction = await db.Database.BeginTransactionAsync();

        await db.Entities.AddRangeAsync(
            new SimpleEntity { _id = ObjectId.GenerateNewId(), name = "transaction-ok" },
            new SimpleEntity { _id = conflictingId, name = "transaction-dup" });

        await Assert.ThrowsAnyAsync<Exception>(() => db.SaveChangesAsync());

        await using (var outsider = SingleEntityDbContext.Create(collection))
        {
            var names = await outsider.Entities.Select(e => e.name).ToListAsync();
            Assert.Contains("existing", names);
            Assert.DoesNotContain("transaction-ok", names);
            Assert.DoesNotContain("transaction-dup", names);
        }

        await transaction.RollbackAsync();

        await using var check = SingleEntityDbContext.Create(collection);
        var final = (await check.Entities.Select(e => e.name).ToListAsync()).OrderBy(n => n).ToList();
        Assert.Equal(["existing"], final);
    }

    [Fact]
    public void Same_context_reads_its_own_writes_inside_explicit_transaction()
    {
        var collection = database.CreateCollection<SimpleEntity>();

        using var db = SingleEntityDbContext.Create(collection);
        using var transaction = db.Database.BeginTransaction();

        db.Entities.Add(new SimpleEntity { name = "first" });
        db.SaveChanges();

        // Same context in same transaction sees the inserted doc
        Assert.Equal("first", Assert.Single(db.Entities).name);

        db.Entities.Add(new SimpleEntity { name = "second" });
        db.SaveChanges();

        // Projections visible inside same transaction
        Assert.Equal(["first", "second"], db.Entities.Select(e => e.name).OrderBy(n => n));
        Assert.Equal(2, db.Entities.Count());

        // Entity reads visible inside same transaction
        Assert.Single(db.Entities, e => e.name == "first");
        Assert.Single(db.Entities, e => e.name == "second");

        // Other context still does not see them
        using (var outsider = SingleEntityDbContext.Create(collection))
        {
            Assert.Empty(outsider.Entities);
        }

        transaction.Rollback();

        using var check = SingleEntityDbContext.Create(collection);
        Assert.Empty(check.Entities);
    }

    [Fact]
    public async Task Same_context_reads_its_own_writes_inside_explicit_transaction_async()
    {
        var collection = database.CreateCollection<SimpleEntity>();

        await using var db = SingleEntityDbContext.Create(collection);
        await using var transaction = await db.Database.BeginTransactionAsync();
        await db.Entities.AddAsync(new SimpleEntity { name = "first" });
        await db.SaveChangesAsync();

        // Same context in same transaction sees the inserted doc
        Assert.Equal("first", Assert.Single(db.Entities).name);

        await db.Entities.AddAsync(new SimpleEntity { name = "second" });
        await db.SaveChangesAsync();

        // Projections visible inside same transaction
        Assert.Equal(["first", "second"], db.Entities.Select(e => e.name).OrderBy(n => n));
        Assert.Equal(2, await db.Entities.CountAsync());

        // Entity reads visible inside same transaction
        Assert.Single(db.Entities, e => e.name == "first");
        Assert.Single(db.Entities, e => e.name == "second");

        // Other context still does not see them
        await using (var outsider = SingleEntityDbContext.Create(collection))
        {
            Assert.Empty(outsider.Entities);
        }

        await transaction.RollbackAsync();

        await using var check = SingleEntityDbContext.Create(collection);
        Assert.Empty(check.Entities);
    }

    [Fact]
    public void Disposing_explicit_transaction_without_commit_or_rollback_does_not_commit()
    {
        var collection = database.CreateCollection<SimpleEntity>();

        using var db = SingleEntityDbContext.Create(collection);
        using var transaction = db.Database.BeginTransaction();
        db.Entities.Add(new SimpleEntity { name = "pending" });
        db.SaveChanges();

        using var check = SingleEntityDbContext.Create(collection);
        Assert.Empty(check.Entities);
    }

    [Fact]
    public async Task Disposing_explicit_transaction_without_commit_or_rollback_does_not_commit_async()
    {
        var collection = database.CreateCollection<SimpleEntity>();

        await using var db = SingleEntityDbContext.Create(collection);
        await using var transaction = await db.Database.BeginTransactionAsync();
        await db.Entities.AddAsync(new SimpleEntity { name = "pending" });
        await db.SaveChangesAsync();

        await using var check = SingleEntityDbContext.Create(collection);
        Assert.Empty(await check.Entities.ToListAsync());
    }

    [Fact]
    public void Can_reuse_context_without_transaction_after_committed_explicit_transaction()
    {
        var collection = database.CreateCollection<SimpleEntity>();

        using var db = SingleEntityDbContext.Create(collection);

        // Seed one entity outside any transaction
        db.Entities.Add(new SimpleEntity { name = "seed" });
        db.SaveChanges();

        // First explicit transaction - commit
        using (var transaction = db.Database.BeginTransaction())
        {
            db.Entities.Add(new SimpleEntity { name = "transaction-committed" });
            db.SaveChanges();
            transaction.Commit();
        }

        // Reuse the same context without an explicit transaction
        db.Entities.Add(new SimpleEntity { name = "post-commit-no-transaction" });
        db.SaveChanges();

        // Validate all expected entities are present
        using var check = SingleEntityDbContext.Create(collection);
        var names = check.Entities.Select(e => e.name).OrderBy(n => n).ToList();
        Assert.Equal(["post-commit-no-transaction", "seed", "transaction-committed"], names);
    }

    [Fact]
    public void Can_reuse_context_without_transaction_after_rolled_back_explicit_transaction()
    {
        var collection = database.CreateCollection<SimpleEntity>();

        using var db = SingleEntityDbContext.Create(collection);

        // Start explicit transaction - rollback
        using (var transaction = db.Database.BeginTransaction())
        {
            db.Entities.Add(new SimpleEntity { name = "transaction-rolled-back" });
            db.SaveChanges();
            transaction.Rollback();
        }

        // Reuse the same context without an explicit transaction
        db.Entities.Add(new SimpleEntity { name = "post-rollback-no-transaction" });
        db.SaveChanges();

        using var check = SingleEntityDbContext.Create(collection);
        var names = check.Entities.Select(e => e.name).OrderBy(n => n).ToList();
        Assert.Equal(["post-rollback-no-transaction"], names);
    }

    [Fact]
    public void Can_start_new_explicit_transaction_on_same_context_after_commit()
    {
        var collection = database.CreateCollection<SimpleEntity>();

        using var db = SingleEntityDbContext.Create(collection);

        using (var transaction = db.Database.BeginTransaction())
        {
            db.Entities.Add(new SimpleEntity { name = "transaction1-committed" });
            db.SaveChanges();
            transaction.Commit();
        }

        using (var transaction = db.Database.BeginTransaction())
        {
            db.Entities.Add(new SimpleEntity { name = "transaction2-committed" });
            db.SaveChanges();
            transaction.Commit();
        }

        using var check = SingleEntityDbContext.Create(collection);
        var names = check.Entities.Select(e => e.name).OrderBy(n => n).ToList();
        Assert.Equal(["transaction1-committed", "transaction2-committed"], names);
    }

    [Fact]
    public void Can_start_new_explicit_transaction_on_same_context_after_rollback()
    {
        var collection = database.CreateCollection<SimpleEntity>();

        using var db = SingleEntityDbContext.Create(collection);

        using (var transaction = db.Database.BeginTransaction())
        {
            db.Entities.Add(new SimpleEntity { name = "transaction1-rolled-back" });
            db.SaveChanges();
            transaction.Rollback();
        }

        using (var transaction = db.Database.BeginTransaction())
        {
            db.Entities.Add(new SimpleEntity { name = "transaction2-committed" });
            db.SaveChanges();
            transaction.Commit();
        }

        using var check = SingleEntityDbContext.Create(collection);
        var names = check.Entities.Select(e => e.name).OrderBy(n => n).ToList();
        Assert.Equal(["transaction2-committed"], names);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Can_execute_transaction_via_execution_strategy(bool succeeds)
    {
        var expectedCount = succeeds ? 2 : 0;
        var collection = database.CreateCollection<SimpleEntity>(values: [succeeds]);

        using (var db = SingleEntityDbContext.Create(collection))
        {
            var strategy = db.Database.CreateExecutionStrategy();

            try
            {
                strategy.ExecuteInTransaction(
                    db,
                    operation: context =>
                    {
                        Assert.NotNull(context.Entities);
                        context.Entities.Add(new SimpleEntity { name = "First" });
                        context.Entities.Add(new SimpleEntity { name = "Second" });
                        context.SaveChanges();
                        if (!succeeds) throw new Exception("Expected failure");
                    },
                    verifySucceeded: _ => true);
            }
            catch (Exception ex) when (ex.Message == "Expected failure")
            {
                // We expect this to fail
            }
        }

        using (var db = SingleEntityDbContext.Create(collection))
        {
            Assert.Equal(expectedCount, db.Entities.Count());
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Can_execute_transaction_via_execution_strategy_async(bool succeeds)
    {
        var expectedCount = succeeds ? 2 : 0;
        var collection = database.CreateCollection<SimpleEntity>(values: [succeeds]);

        await using (var db = SingleEntityDbContext.Create(collection))
        {
            var strategy = db.Database.CreateExecutionStrategy();

            try
            {
                await strategy.ExecuteInTransactionAsync(
                    db,
                    operation: async (context, cancellationToken) =>
                    {
                        Assert.NotNull(context.Entities);
                        context.Entities.Add(new SimpleEntity { name = "First" });
                        context.Entities.Add(new SimpleEntity { name = "Second" });
                        await context.SaveChangesAsync(cancellationToken);
                        if (!succeeds) throw new Exception("Expected failure");
                    },
                    verifySucceeded: (_, _) => Task.FromResult(true));
            }
            catch (Exception ex) when (ex.Message == "Expected failure")
            {
                // We expect this to fail
            }
        }

        await using (var db = SingleEntityDbContext.Create(collection))
        {
            Assert.Equal(expectedCount, db.Entities.Count());
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Disposing_a_transaction_that_failed_to_commit_frees_the_context(bool async)
    {
        var collection = database.CreateCollection<SimpleEntity>(values: [async]);
        await using var db = SingleEntityDbContext.Create(collection);

        var transaction = db.Database.BeginTransaction();
        db.Entities.Add(new SimpleEntity { name = "lost" });
        db.SaveChanges();

        // Abort behind the wrapper's back so the driver refuses the commit
        ((MongoTransaction)transaction).Session.AbortTransaction();

        await AssertDisposingAFailedTransactionFreesTheContext<InvalidOperationException>(db, async, async () =>
        {
            if (async) await transaction.CommitAsync();
            else transaction.Commit();
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Disposing_a_transaction_that_failed_to_roll_back_frees_the_context(bool async)
    {
        var collection = database.CreateCollection<SimpleEntity>(values: [async]);
        await using var db = SingleEntityDbContext.Create(collection);

        var transaction = db.Database.BeginTransaction();
        db.Entities.Add(new SimpleEntity { name = "lost" });
        db.SaveChanges();

        // Abort behind the wrapper's back so the driver refuses a second abort
        ((MongoTransaction)transaction).Session.AbortTransaction();

        await AssertDisposingAFailedTransactionFreesTheContext<InvalidOperationException>(db, async, async () =>
        {
            if (async) await transaction.RollbackAsync();
            else transaction.Rollback();
        });
    }

    [Fact]
    public async Task Disposing_a_transaction_whose_commit_was_cancelled_frees_the_context()
    {
        var collection = database.CreateCollection<SimpleEntity>();
        await using var db = SingleEntityDbContext.Create(collection);

        var transaction = await db.Database.BeginTransactionAsync();
        db.Entities.Add(new SimpleEntity { name = "lost" });
        await db.SaveChangesAsync();

        await AssertDisposingAFailedTransactionFreesTheContext<OperationCanceledException>(db, async: true,
            () => transaction.CommitAsync(new CancellationToken(canceled: true)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_rollback_that_throws_during_dispose_frees_the_context(bool async)
    {
        var collection = database.CreateCollection<SimpleEntity>(values: [async]);
        await using var db = SingleEntityDbContext.Create(collection);

        var transaction = db.Database.BeginTransaction();
        db.Entities.Add(new SimpleEntity { name = "lost" });
        db.SaveChanges();

        // Abort behind the wrapper's back so the rollback that dispose performs throws
        ((MongoTransaction)transaction).Session.AbortTransaction();

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            if (async) await transaction.DisposeAsync();
            else transaction.Dispose();
        });

        AssertContextIsFree(db);
    }

    private static async Task AssertDisposingAFailedTransactionFreesTheContext<TException>(
        SingleEntityDbContext<SimpleEntity> db,
        bool async,
        Func<Task> fail)
        where TException : Exception
    {
        var transaction = db.Database.CurrentTransaction!;
        await Assert.ThrowsAnyAsync<TException>(fail);

        if (async) await transaction.DisposeAsync();
        else transaction.Dispose();

        AssertContextIsFree(db);
    }

    private static void AssertContextIsFree(SingleEntityDbContext<SimpleEntity> db)
    {
        Assert.Null(db.Database.CurrentTransaction);

        db.Entities.Add(new SimpleEntity { name = "without transaction" });
        db.SaveChanges();

        using (var next = db.Database.BeginTransaction())
        {
            db.Entities.Add(new SimpleEntity { name = "next transaction" });
            db.SaveChanges();
            next.Commit();
        }

        var names = db.Entities.AsNoTracking().Select(e => e.name).OrderBy(n => n).ToList();
        Assert.Equal(["next transaction", "without transaction"], names);
    }
}
