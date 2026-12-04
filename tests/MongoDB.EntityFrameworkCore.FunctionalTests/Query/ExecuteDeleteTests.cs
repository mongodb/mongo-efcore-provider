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

using System;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.Driver.Core.Events;
using MongoDB.EntityFrameworkCore.Diagnostics;
using MongoDB.EntityFrameworkCore.Storage;
using Xunit;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Query;

public class ExecuteDeleteTests(TemporaryDatabaseFixture database)
    : IClassFixture<TemporaryDatabaseFixture>
{
    private class Order
    {
        public ObjectId _id { get; set; }
        public string Status { get; set; } = null!; // mapped to "state" via HasElementName
        public int Quantity { get; set; }
    }

    private static readonly Action<ModelBuilder> ConfigureModel = mb =>
    {
        mb.Entity<Order>().Property(e => e.Status).HasElementName("state");
    };

    // The driver's own translation failure prints the failing expression with its constants and captured values inlined. An exception
    // message is often logged or shown, so with sensitive-data logging off none of that may reach the driver detail or the inner
    // exception. (The expression EF prints at the start of its own message is EF's standard translation-failure text.)
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteDelete_two_phase_translation_failure_does_not_echo_predicate_values(bool async)
    {
        using var db = CreateSeededContext(async: async);
        var captured = "SECRET-CAPTURED-VALUE";
        var source = db.Entities
            .Where(o => db.Entities.Where(x => x.Status == "SECRET-LITERAL-VALUE" && x.Status == captured)
                .GroupBy(x => x.Status).Count() > 1)
            .OrderBy(o => o.Quantity).Take(1);

        var ex = async
            ? await Assert.ThrowsAsync<InvalidOperationException>(() => source.ExecuteDeleteAsync())
            : Assert.Throws<InvalidOperationException>(() => source.ExecuteDelete());

        Assert.Contains("could not be translated", ex.Message);
        Assert.DoesNotContain("SECRET-CAPTURED-VALUE", ex.Message);
        Assert.NotNull(ex.InnerException);
        for (var e = ex.InnerException; e != null; e = e.InnerException)
        {
            Assert.IsNotType<MongoDB.Driver.Linq.ExpressionNotSupportedException>(e);
            Assert.DoesNotContain("SECRET-LITERAL-VALUE", e.Message);
            Assert.DoesNotContain("SECRET-CAPTURED-VALUE", e.Message);
        }
    }

    // With sensitive-data logging on, the driver's description is kept, as it is in the bulk Command.
    [Fact]
    public void ExecuteDelete_two_phase_translation_failure_keeps_the_driver_detail_with_sensitive_logging()
    {
        var collection = database.CreateCollection<Order>();
        using var db = SingleEntityDbContext.Create(
            collection, ConfigureModel, optionsBuilderAction: o => o.EnableSensitiveDataLogging());
        var captured = "VISIBLE-CAPTURED-VALUE";
        var source = db.Entities
            .Where(o => db.Entities.Where(x => x.Status == captured).GroupBy(x => x.Status).Count() > 1)
            .OrderBy(o => o.Quantity).Take(1);

        var ex = Assert.Throws<InvalidOperationException>(() => source.ExecuteDelete());

        var all = new System.Text.StringBuilder();
        for (Exception? e = ex; e != null; e = e.InnerException)
        {
            all.AppendLine(e.Message);
        }

        Assert.Contains("VISIBLE-CAPTURED-VALUE", all.ToString());
    }

    private SingleEntityDbContext<Order> CreateSeededContext(
        LoggerFactory? loggerFactory = null, bool? async = null, [CallerMemberName] string? collectionName = null)
    {
        // `async` is an extra discriminator, not a behavioral flag on this helper: [CallerMemberName] resolves to
        // the enclosing *method*, which is identical for both cases of a [Theory][InlineData(false)][InlineData(true)]
        // conversion. Without threading it through to CreateCollection's name, the sync and async cases would
        // silently share one collection -- and CreateCollection does not fail or drop-and-recreate on a name
        // collision, it just hands back the existing collection (verified empirically), so the collision would be
        // invisible rather than a loud failure.
        var collection = async is null
            ? database.CreateCollection<Order>(collectionName)
            : database.CreateCollection<Order>(collectionName, async);

        using (var seedDb = SingleEntityDbContext.Create(collection, ConfigureModel))
        {
            seedDb.AddRange(
                new Order { _id = ObjectId.GenerateNewId(), Status = "open", Quantity = 10 },
                new Order { _id = ObjectId.GenerateNewId(), Status = "open", Quantity = 20 },
                new Order { _id = ObjectId.GenerateNewId(), Status = "closed", Quantity = 30 });
            seedDb.SaveChanges();
        }

        return loggerFactory == null
            ? SingleEntityDbContext.Create(collection, ConfigureModel)
            : SingleEntityDbContext.Create(collection, loggerFactory, ConfigureModel);
    }

    [Fact]
    public void ExecuteDelete_with_predicate_deletes_matching_and_returns_count()
    {
        using var db = CreateSeededContext();

        var deleted = db.Entities.Where(o => o.Status == "open").ExecuteDelete();

        Assert.Equal(2, deleted);
        Assert.Equal(1, db.Entities.Count());
        Assert.Equal("closed", db.Entities.Single().Status);
    }

    [Fact]
    public async Task ExecuteDeleteAsync_with_predicate_deletes_matching_and_returns_count()
    {
        using var db = CreateSeededContext();

        var deleted = await db.Entities.Where(o => o.Quantity >= 20).ExecuteDeleteAsync();

        Assert.Equal(2, deleted);
        Assert.Equal(1, db.Entities.Count());
        Assert.Equal(10, db.Entities.Single().Quantity);
    }

    [Fact]
    public void ExecuteDelete_without_predicate_deletes_everything()
    {
        using var db = CreateSeededContext();

        var deleted = db.Entities.ExecuteDelete();

        Assert.Equal(3, deleted);
        Assert.Equal(0, db.Entities.Count());
    }

    [Fact]
    public void ExecuteDelete_with_OrderBy_and_no_Take_deletes_everything()
    {
        // OrderBy alone (without Skip/Take) stays on the single-command path -- ordering with no paging
        // cannot change which documents are affected, so this deletes everything just like an unordered
        // ExecuteDelete() would.
        using var db = CreateSeededContext();

        var deleted = db.Entities.OrderBy(o => o.Quantity).ExecuteDelete();

        Assert.Equal(3, deleted);
        Assert.Equal(0, db.Entities.Count());
    }

    [Fact]
    public void ExecuteDelete_with_OrderBy_and_no_paging_uses_the_single_command_path()
    {
        var (loggerFactory, spyLogger) = SpyLoggerProvider.Create();
        using var db = CreateSeededContext(loggerFactory);

        var deleted = db.Entities.Where(o => o.Status == "open").OrderBy(o => o.Quantity).ExecuteDelete();

        Assert.Equal(2, deleted);
        Assert.Contains("Strategy=SingleCommand", spyLogger.GetLogMessageByEventId(MongoEventId.ExecutingBulkDelete));
    }

    [Fact]
    public void ExecuteDelete_with_Distinct_and_no_paging_uses_the_single_command_path()
    {
        var (loggerFactory, spyLogger) = SpyLoggerProvider.Create();
        using var db = CreateSeededContext(loggerFactory);

        var deleted = db.Entities.Where(o => o.Status == "open").Distinct().ExecuteDelete();

        Assert.Equal(2, deleted);
        Assert.Contains("Strategy=SingleCommand", spyLogger.GetLogMessageByEventId(MongoEventId.ExecutingBulkDelete));
    }

    [Fact]
    public void ExecuteDelete_with_OrderBy_and_no_paging_works_under_AutoTransactionBehavior_Never()
    {
        using var db = CreateSeededContext();
        db.Database.AutoTransactionBehavior = AutoTransactionBehavior.Never;

        // Ordering without paging does not change the affected set, so it must not demand a transaction.
        var deleted = db.Entities.Where(o => o.Status == "open").OrderBy(o => o.Quantity).ExecuteDelete();

        Assert.Equal(2, deleted);
    }

    [Fact]
    public void ExecuteDelete_with_OrderBy_Take_still_uses_the_two_phase_path()
    {
        var (loggerFactory, spyLogger) = SpyLoggerProvider.Create();
        using var db = CreateSeededContext(loggerFactory);

        var deleted = db.Entities.OrderBy(o => o.Quantity).Take(2).ExecuteDelete();

        Assert.Equal(2, deleted);
        Assert.Contains(
            "Strategy=TwoPhase", spyLogger.GetBulkLogMessageByEventId(MongoEventId.ExecutingBulkDelete, "WriteTargets"));
    }

    [Fact]
    public void ExecuteDelete_with_bare_Skip_and_no_Take_still_uses_the_two_phase_path()
    {
        var (loggerFactory, spyLogger) = SpyLoggerProvider.Create();
        using var db = CreateSeededContext(loggerFactory);

        // Skip alone (no Take) still changes the affected set, so it must stay two-phase even without Take.
        var deleted = db.Entities.OrderBy(o => o.Quantity).Skip(1).ExecuteDelete();

        Assert.Equal(2, deleted);
        Assert.Contains(
            "Strategy=TwoPhase", spyLogger.GetBulkLogMessageByEventId(MongoEventId.ExecutingBulkDelete, "WriteTargets"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteDelete_logs_ExecutedBulkDelete_event_with_count(bool async)
    {
        var (loggerFactory, spyLogger) = SpyLoggerProvider.Create();
        var collection = database.CreateCollection<Order>(nameof(ExecuteDelete_logs_ExecutedBulkDelete_event_with_count), async);

        using (var seedDb = SingleEntityDbContext.Create(collection, ConfigureModel))
        {
            seedDb.AddRange(
                new Order { _id = ObjectId.GenerateNewId(), Status = "open", Quantity = 10 },
                new Order { _id = ObjectId.GenerateNewId(), Status = "open", Quantity = 20 },
                new Order { _id = ObjectId.GenerateNewId(), Status = "closed", Quantity = 30 });
            seedDb.SaveChanges();
        }

        using var db = SingleEntityDbContext.Create(collection, loggerFactory, ConfigureModel);

        var deleted = async
            ? await db.Entities.Where(o => o.Status == "open").ExecuteDeleteAsync()
            : db.Entities.Where(o => o.Status == "open").ExecuteDelete();

        Assert.Equal(2, deleted);

        var executingMessage = spyLogger.GetLogMessageByEventId(MongoEventId.ExecutingBulkDelete);
        Assert.Contains("Executing Bulk Delete", executingMessage);
        Assert.Contains($"Collection='{collection.CollectionNamespace}'", executingMessage);

        var executedMessage = spyLogger.GetLogMessageByEventId(MongoEventId.ExecutedBulkDelete);
        Assert.Contains("Executed Bulk Delete", executedMessage);
        Assert.Contains($"Collection='{collection.CollectionNamespace}'", executedMessage);
        Assert.Contains("Deleted=2", executedMessage);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteDelete_with_two_Where_clauses_deletes_matching_both_and_returns_count(bool async)
    {
        using var db = CreateSeededContext(async: async);

        var deleted = async
            ? await db.Entities
                .Where(o => o.Status == "open")
                .Where(o => o.Quantity >= 20)
                .ExecuteDeleteAsync()
            : db.Entities
                .Where(o => o.Status == "open")
                .Where(o => o.Quantity >= 20)
                .ExecuteDelete();

        Assert.Equal(1, deleted);
        Assert.Equal(2, db.Entities.Count());
        Assert.DoesNotContain(db.Entities.ToList(), o => o.Status == "open" && o.Quantity >= 20);
    }

    [Fact]
    public void ExecuteDelete_with_Where_either_side_of_OrderBy_applies_both_predicates()
    {
        using var db = CreateSeededContext();

        // Both predicates must survive: the walk steps over OrderBy rather than stopping at it. Seed data is
        // {open,10}, {open,20}, {closed,30} -- only {open,20} satisfies both Status == "open" and Quantity > 15.
        var deleted = db.Entities
            .Where(o => o.Status == "open")
            .OrderBy(o => o.Quantity)
            .Where(o => o.Quantity > 15)
            .ExecuteDelete();

        Assert.Equal(1, deleted);
        Assert.Equal(2, db.Entities.Count());
    }

    [Fact]
    public void ExecuteDelete_with_Where_around_OrderBy_ThenBy_uses_the_single_command_path()
    {
        var (loggerFactory, spyLogger) = SpyLoggerProvider.Create();
        using var db = CreateSeededContext(loggerFactory);

        // Covers the ThenBy arm of both switches, and predicate collection across an OrderBy+ThenBy pair.
        // Seed data is {open,10}, {open,20}, {closed,30} -- only {open,20} satisfies both predicates.
        var deleted = db.Entities
            .Where(o => o.Status == "open")
            .OrderBy(o => o.Status)
            .ThenBy(o => o.Quantity)
            .Where(o => o.Quantity > 15)
            .ExecuteDelete();

        Assert.Equal(1, deleted);
        Assert.Equal(2, db.Entities.Count());
        Assert.Contains("Strategy=SingleCommand", spyLogger.GetLogMessageByEventId(MongoEventId.ExecutingBulkDelete));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteDelete_with_OrderBy_Take_deletes_lowest_quantities(bool async)
    {
        using var db = CreateSeededContext(async: async);

        var deleted = async
            ? await db.Entities.OrderBy(o => o.Quantity).Take(2).ExecuteDeleteAsync()
            : db.Entities.OrderBy(o => o.Quantity).Take(2).ExecuteDelete();

        Assert.Equal(2, deleted);
        var remaining = db.Entities.OrderBy(o => o.Quantity).ToList();
        Assert.Single(remaining);
        Assert.Equal(30, remaining[0].Quantity);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteDelete_with_Where_and_Skip_Take_scopes_to_window(bool async)
    {
        using var db = CreateSeededContext(async: async);

        var deleted = async
            ? await db.Entities.Where(o => o.Status == "open").OrderBy(o => o.Quantity).Skip(1).Take(1).ExecuteDeleteAsync()
            : db.Entities.Where(o => o.Status == "open").OrderBy(o => o.Quantity).Skip(1).Take(1).ExecuteDelete();

        Assert.Equal(1, deleted);
        Assert.Equal(2, db.Entities.Count());
        Assert.DoesNotContain(db.Entities.ToList(), o => o.Quantity == 20);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteDelete_two_phase_empty_target_returns_zero(bool async)
    {
        using var db = CreateSeededContext(async: async);

        var deleted = async
            ? await db.Entities.Where(o => o.Status == "nonexistent").OrderBy(o => o.Quantity).Take(5).ExecuteDeleteAsync()
            : db.Entities.Where(o => o.Status == "nonexistent").OrderBy(o => o.Quantity).Take(5).ExecuteDelete();

        Assert.Equal(0, deleted);
        Assert.Equal(3, db.Entities.Count());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteDelete_two_phase_rolls_back_inside_user_transaction(bool async)
    {
        using var db = CreateSeededContext(async: async);

        // Genuinely exercise the async transaction API on the async case (BeginTransactionAsync/RollbackAsync),
        // not just the async delete call -- otherwise this would only prove the delete itself is awaitable, not
        // that it composes correctly with an async ambient transaction.
        if (async)
        {
            using var tx = await db.Database.BeginTransactionAsync();
            var deleted = await db.Entities.OrderBy(o => o.Quantity).Take(2).ExecuteDeleteAsync();
            Assert.Equal(2, deleted);
            await tx.RollbackAsync();
        }
        else
        {
            using var tx = db.Database.BeginTransaction();
            var deleted = db.Entities.OrderBy(o => o.Quantity).Take(2).ExecuteDelete();
            Assert.Equal(2, deleted);
            tx.Rollback();
        }

        Assert.Equal(3, db.Entities.Count());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteDelete_two_phase_with_AutoTransactionBehavior_Never_throws_and_changes_nothing(bool async)
    {
        using var db = CreateSeededContext(async: async);
        db.Database.AutoTransactionBehavior = AutoTransactionBehavior.Never;

        // The exception is thrown before the first await -- RunInBulkTransaction's AutoTransactionBehavior.Never
        // guard runs synchronously at the top of both ExecuteDelete and ExecuteDeleteAsync, before phase 1 ever
        // starts. A method that throws synchronously from an async signature is exactly the kind of thing that
        // breaks silently (turns into a genuinely-async, differently-timed failure) when someone later adds an
        // await earlier in the call path -- pinning ThrowsAsync here keeps that regression visible.
        var ex = async
            ? await Assert.ThrowsAsync<InvalidOperationException>(
                () => db.Entities.OrderBy(o => o.Quantity).Take(2).ExecuteDeleteAsync())
            : Assert.Throws<InvalidOperationException>(
                () => db.Entities.OrderBy(o => o.Quantity).Take(2).ExecuteDelete());

        Assert.Contains("AutoTransactionBehavior", ex.Message);
        Assert.Equal(3, db.Entities.Count()); // nothing deleted
    }

    [Fact]
    public async Task ExecuteDeleteAsync_two_phase_cancelled_after_phase_1_still_aborts_transaction_on_the_wire()
    {
        // Regression test for the cleanup path, not exception classification -- contrast with
        // ExecuteUpdateTests.cs's ExecuteUpdateAsync_two_phase_propagates_cancellation_unchanged_during_phase_1_materialization,
        // which pins that a cancelled bulk op surfaces a real OperationCanceledException. This one pins that the
        // auto-started transaction is actually aborted on the server, not merely marked aborted client-side.
        //
        // An ILogger/TransactionRolledBack assertion cannot discriminate here: the driver's own
        // CoreSession.AbortTransaction(Async) swallows every exception internally ("ignore all errors per spec"),
        // so MongoTransaction.RollbackAsync logs TransactionRolledBack and returns normally whether or not the
        // abortTransaction command ever reached the server -- with an already-cancelled token, the command is
        // dropped before the wire write (the driver's own pre-flight cancellation check), yet the driver still
        // marks the transaction Aborted client-side regardless, which also disables its own dispose-time retry.
        // The only way to tell "aborted for real" apart from "marked aborted but never sent" is to watch what
        // actually went over the wire, via CommandCaptureSpy.
        //
        // Cancelling before the call starts isn't enough to exercise this: phase 1's own materialization query
        // then never reaches the wire either, so the transaction stays genuinely empty server-side and there is
        // nothing to abort either way. To get a transaction that has actually started server-side (phase 1's
        // aggregate carries txnNumber + startTransaction) and *then* gets cancelled -- the scenario where cleanup
        // actually matters -- the token is cancelled deterministically the moment phase 1's aggregate succeeds,
        // via a CommandSucceededEvent hook, rather than by a fixed delay.
        var collectionName = nameof(ExecuteDeleteAsync_two_phase_cancelled_after_phase_1_still_aborts_transaction_on_the_wire);
        var collection = database.CreateCollection<Order>(collectionName);

        using (var seedDb = SingleEntityDbContext.Create(collection, ConfigureModel))
        {
            seedDb.AddRange(
                new Order { _id = ObjectId.GenerateNewId(), Status = "open", Quantity = 10 },
                new Order { _id = ObjectId.GenerateNewId(), Status = "open", Quantity = 20 },
                new Order { _id = ObjectId.GenerateNewId(), Status = "closed", Quantity = 30 });
            seedDb.SaveChanges();
        }

        // A dedicated client with a command spy attached, pointed at the same database/collection the fixture
        // just seeded, so the delete below runs through a client whose wire traffic we can inspect.
        var clientSettings = MongoClientSettings.FromConnectionString(database.TestServer.ConnectionString);
        var commandSpy = CommandCaptureSpy.AttachTo(clientSettings);

        using var cts = new CancellationTokenSource();
        var phase1Completed = 0;
        var abortTransactionSucceeded = 0;
        clientSettings.ClusterConfigurator += builder => builder.Subscribe<CommandSucceededEvent>(e =>
        {
            switch (e.CommandName)
            {
                case "aggregate" when Interlocked.Exchange(ref phase1Completed, 1) == 0:
                    // Cancel the instant phase 1's id materialization (OrderBy+Take) succeeds, before phase 2
                    // (the actual delete) gets a chance to run. Cancellation callbacks run synchronously on the
                    // thread that calls Cancel(), so this re-enters the driver's own message-receive path --
                    // intentional, left as-is: any misbehaviour from that would surface as a loud failure here,
                    // not a silent false pass.
                    cts.Cancel();
                    break;

                case "abortTransaction":
                    Interlocked.Exchange(ref abortTransactionSucceeded, 1);
                    break;
            }
        });

        using var spyClient = new MongoClient(clientSettings);
        var spyCollection = spyClient
            .GetDatabase(database.MongoDatabase.DatabaseNamespace.DatabaseName)
            .GetCollection<Order>(collectionName);

        using var db = SingleEntityDbContext.Create(spyCollection, ConfigureModel);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => db.Entities.OrderBy(o => o.Quantity).Take(2).ExecuteDeleteAsync(cts.Token));

        // Cheap regression guard, kept because it's free -- but not the substantive assertion: this alone would
        // pass even without the fix, since phase 2 never got to run.
        Assert.Equal(3, db.Entities.Count());

        // The substantive assertion: cleanup must actually put abortTransaction on the wire, and it must
        // succeed there -- CommandStartedEvent alone would still pass if the abort failed on the wire, since
        // the driver swallows abort errors internally (see the comment above).
        Assert.Contains("abortTransaction", commandSpy.CommandNames);
        Assert.Equal(1, abortTransactionSucceeded);
    }

    [Fact]
    public async Task ExecuteDeleteAsync_two_phase_streams_every_id_across_multiple_getMore_batches()
    {
        // MaterializeIdsAsync (MongoBulkOperationExecutor) drains phase 1's cursor itself, via
        // ToCursorAsync + a hand-rolled MoveNextAsync loop, rather than delegating to the driver's ToListAsync
        // as it used to. That loop is new code the driver used to own -- if it only processed the cursor's
        // first batch, exited early, or mishandled an empty first batch, ids would be silently truncated and a
        // two-phase delete would affect fewer documents than it should, with no exception to signal it.
        //
        // Neither the driver nor this provider exposes a way to force a small batchSize on this path (checked
        // against /Users/arthur.vickers/code/driver2: AggregateOptions.BatchSize/FindOptions.BatchSize both
        // default to null, and BuildTargetIdQuery's collection.AsQueryable() call never sets one), so the only
        // way to force phase 1's cursor across more than one getMore round trip is to seed comfortably past
        // the server's own first-batch cap (documented behaviour: ~101 documents or 16MB, whichever is smaller,
        // for the initial batch). 250 tiny documents clears that with margin. The getMore assertion below
        // confirms this actually happened for this seed size, rather than asserting a multi-batch claim that
        // the test never checks.
        const int seedCount = 250;
        var collectionName = nameof(ExecuteDeleteAsync_two_phase_streams_every_id_across_multiple_getMore_batches);
        var collection = database.CreateCollection<Order>(collectionName);

        using (var seedDb = SingleEntityDbContext.Create(collection, ConfigureModel))
        {
            seedDb.AddRange(Enumerable.Range(0, seedCount)
                .Select(i => new Order { _id = ObjectId.GenerateNewId(), Status = "open", Quantity = i }));
            seedDb.SaveChanges();
        }

        // A dedicated client with a command spy attached, so the multi-batch claim above is checked rather
        // than assumed -- see CommandCaptureSpy.
        var clientSettings = MongoClientSettings.FromConnectionString(database.TestServer.ConnectionString);
        var commandSpy = CommandCaptureSpy.AttachTo(clientSettings);
        using var spyClient = new MongoClient(clientSettings);
        var spyCollection = spyClient
            .GetDatabase(database.MongoDatabase.DatabaseNamespace.DatabaseName)
            .GetCollection<Order>(collectionName);

        using var db = SingleEntityDbContext.Create(spyCollection, ConfigureModel);

        // A bare Skip (no Take) keeps this on the two-phase path -- see
        // ExecuteDelete_with_bare_Skip_and_no_Take_still_uses_the_two_phase_path -- while still targeting
        // effectively every seeded document, so a truncating drain loop loses count rather than merely
        // changing which documents survive.
        var deleted = await db.Entities.OrderBy(o => o.Quantity).Skip(1).ExecuteDeleteAsync();

        Assert.Equal(seedCount - 1, deleted);
        Assert.Equal(1, db.Entities.Count());

        // The falsifiable core of this test: a truncating loop (stops after the first batch, mishandles an
        // empty first batch, etc.) would return a short id list here and this count would come back below
        // seedCount - 1, or phase 2 would leave more than one document behind. Both assertions above already
        // catch that; this one confirms the scenario is the one claimed -- more than one getMore round trip --
        // rather than the server handing back all 250 documents in a single batch for this seed size.
        var getMoreCount = commandSpy.CommandNames.Count(name => name == "getMore");
        Assert.True(
            getMoreCount > 0,
            $"Expected phase 1's cursor to span more than one batch (at least one getMore), but observed none. "
            + $"Commands seen: {string.Join(", ", commandSpy.CommandNames)}.");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteDelete_two_phase_splits_phase_2_across_batches_inside_one_transaction(bool async)
    {
        // Phase 2 splits the harvested ids into at most MaxIdsPerBulkCommand per `{ _id: { $in: [...] } }`
        // command. That default (50,000) is far beyond what any test can reasonably seed, so this test shrinks
        // the ceiling through MongoBulkOperationExecutor's internal, scoped override -- without it the loop
        // could only ever be observed running a single batch, which is indistinguishable from the unbatched code
        // this test exists to protect against.
        //
        // Three separate claims are pinned, each of which fails on a different plausible bug:
        //   1. `deleted` is the total across batches -- a loop that overwrites instead of accumulating reports
        //      the last batch's 1, and one that exits after the first batch reports 2, never 7;
        //   2. exactly expectedBatches `delete` commands reached the wire (if batching silently didn't happen
        //      this is 1, so the test cannot pass by accident on unbatched code);
        //   3. exactly one `commitTransaction` (the atomicity claim in MongoBulkOperationExecutor's comment --
        //      every batch runs on the transaction phase 1 already opened, so they commit or abort together --
        //      asserted rather than left as prose).
        //
        // Claim 3 is narrower than it may read: it proves no *extra* commit happened, i.e. the batches were not
        // each wrapped in their own transaction. It does not prove every batch carried the session, because a
        // batch sent without it (collection.DeleteMany(filter) rather than DeleteMany(session, filter)) would
        // still produce these same 4 deletes and 1 commit. Pinning that would need the spy to capture command
        // *documents* and inspect lsid/txnNumber, which CommandCaptureSpy.CommandNames deliberately does not
        // expose; the session-passing itself is instead visible by inspection in the four *ByIds loops.
        const int seedCount = 7;
        const int batchSize = 2;
        const int expectedBatches = 4; // ceil(7 / 2)

        var collectionName =
            $"{nameof(ExecuteDelete_two_phase_splits_phase_2_across_batches_inside_one_transaction)}{async}";
        var collection = database.CreateCollection<Order>(collectionName);

        using (var seedDb = SingleEntityDbContext.Create(collection, ConfigureModel))
        {
            seedDb.AddRange(Enumerable.Range(0, seedCount)
                .Select(i => new Order { _id = ObjectId.GenerateNewId(), Status = "open", Quantity = i }));
            seedDb.SaveChanges();
        }

        // Seeding above goes through the fixture's own client; the delete below runs through a dedicated client
        // whose wire traffic the spy can count, so claims 2 and 3 observe commands rather than inferring them.
        var clientSettings = MongoClientSettings.FromConnectionString(database.TestServer.ConnectionString);
        var commandSpy = CommandCaptureSpy.AttachTo(clientSettings);
        using var spyClient = new MongoClient(clientSettings);
        var spyCollection = spyClient
            .GetDatabase(database.MongoDatabase.DatabaseNamespace.DatabaseName)
            .GetCollection<Order>(collectionName);

        var (loggerFactory, spyLogger) = SpyLoggerProvider.Create();
        using var db = SingleEntityDbContext.Create(spyCollection, loggerFactory, ConfigureModel);

        int deleted;
        using (MongoBulkOperationExecutor.OverrideMaxIdsPerBulkCommand(batchSize))
        {
            // OrderBy + Take keeps this on the two-phase path while targeting every seeded document.
            deleted = async
                ? await db.Entities.OrderBy(o => o.Quantity).Take(seedCount).ExecuteDeleteAsync()
                : db.Entities.OrderBy(o => o.Quantity).Take(seedCount).ExecuteDelete();
        }

        // Snapshot the wire counts immediately, before the verification read below: that read goes through the
        // same spy client, so its own traffic is recorded too. It only produces `aggregate` today, but counting
        // after it would couple the command-count and commitTransaction assertions to any future change in how
        // reads are issued (or in whether they use a transaction) -- and the resulting failure would look like a
        // batching bug rather than what it was.
        var deleteCommandCount = commandSpy.CommandNames.Count(name => name == "delete");
        var commitCount = commandSpy.CommandNames.Count(name => name == "commitTransaction");

        Assert.Equal(seedCount, deleted);
        Assert.Equal(0, db.Entities.Count());

        Assert.Equal(expectedBatches, deleteCommandCount);
        Assert.Equal(1, commitCount);

        // The diagnostics shape this ships: every round trip (the ReadTargets read, then each phase-2 batch) raises
        // its own Executing event followed by its own Executed event, each carrying that round trip's counts -- see
        // MongoBulkOperationExecutor's comment above ReadTargets/DeleteByIds. GetLogMessageByEventId cannot be used
        // here -- it asserts a single match and would fail confusingly on the multi-batch events.
        var executingMessages = spyLogger.GetLogMessagesByEventId(MongoEventId.ExecutingBulkDelete);
        Assert.Equal(expectedBatches + 1, executingMessages.Count);
        Assert.All(executingMessages, message => Assert.Contains("Strategy=TwoPhase", message));

        // The WriteTargets Executing events report their own batch's id count, not the run total: 2 + 2 + 2 + 1 = 7.
        // The trailing comma matters -- the message renders "Targets={targetCount}, Command=...", so "Targets=1,"
        // cannot also match a hypothetical "Targets=10".
        Assert.Equal(expectedBatches - 1, executingMessages.Count(message => message.Contains("Phase=WriteTargets,") && message.Contains("Targets=2,")));
        Assert.Equal(1, executingMessages.Count(message => message.Contains("Phase=WriteTargets,") && message.Contains("Targets=1,")));

        // The ReadTargets Executed event reports how many ids the read found; the WriteTargets Executed events each
        // report their own batch's deletions, and a subscriber sums them for the total.
        var executedMessages = spyLogger.GetLogMessagesByEventId(MongoEventId.ExecutedBulkDelete);
        Assert.Equal(expectedBatches + 1, executedMessages.Count);
        Assert.Contains(
            $"Targets={seedCount},", Assert.Single(executedMessages, message => message.Contains("Phase=ReadTargets,")));
        Assert.Equal(
            seedCount,
            executedMessages
                .Where(message => message.Contains("Phase=WriteTargets,"))
                .Sum(message => CountAfterLabel(message, "Deleted=")));

        static long CountAfterLabel(string message, string label)
        {
            var start = message.IndexOf(label) + label.Length;
            var end = message.IndexOf(',', start);
            return long.Parse(end < 0 ? message[start..] : message[start..end], System.Globalization.CultureInfo.InvariantCulture);
        }
    }

    // A stand-in for any IDbContextTransaction implementation that is not a MongoTransaction. Implements the
    // full interface surface (checked against the pinned EF version, not assumed) so it satisfies the compiler
    // regardless of which EF9+ version is active.
    private sealed class NotAMongoTransaction : IDbContextTransaction
    {
        public Guid TransactionId { get; } = Guid.NewGuid();
        public bool SupportsSavepoints => false;
        public void Commit() { }
        public void Rollback() { }
        public Task CommitAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task RollbackAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void CreateSavepoint(string name) { }
        public Task CreateSavepointAsync(string name, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void ReleaseSavepoint(string name) { }
        public Task ReleaseSavepointAsync(string name, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void RollbackToSavepoint(string name) { }
        public Task RollbackToSavepointAsync(string name, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteDelete_two_phase_with_a_foreign_ambient_transaction_throws_rather_than_running_unprotected(bool async)
    {
        // The sync and async cases need distinct collections: CreateSeededContext's [CallerMemberName] default
        // is the same for both Theory invocations, and without a discriminator they'd collide on one collection.
        using var db = CreateSeededContext(
            collectionName: $"{nameof(ExecuteDelete_two_phase_with_a_foreign_ambient_transaction_throws_rather_than_running_unprotected)}{async}");
        var manager = (MongoTransactionManager)db.Database.GetService<IDbContextTransactionManager>();
        manager.CurrentTransaction = new NotAMongoTransaction();

        var query = db.Entities.OrderBy(o => o.Quantity).Take(1);
        var ex = async
            ? await Assert.ThrowsAsync<InvalidOperationException>(() => query.ExecuteDeleteAsync())
            : Assert.Throws<InvalidOperationException>(() => query.ExecuteDelete());

        Assert.Contains("transaction", ex.Message);

        // Clear the foreign ambient transaction before reading back: it isn't a MongoTransaction, so the read
        // path's own `as MongoTransaction` cast would also yield a null session here, but there is no reason to
        // depend on that — the assertion should stand on its own regardless of what CurrentTransaction is.
        manager.CurrentTransaction = null;
        Assert.Equal(3, db.Entities.Count());
    }

    [Fact]
    public void ExecuteDelete_single_command_with_AutoTransactionBehavior_Never_still_works()
    {
        using var db = CreateSeededContext();
        db.Database.AutoTransactionBehavior = AutoTransactionBehavior.Never;

        // Where-only path is single-command and needs no transaction — Never must not affect it.
        var deleted = db.Entities.Where(o => o.Status == "open").ExecuteDelete();

        Assert.Equal(2, deleted);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteDelete_with_Distinct_deletes_matching(bool async)
    {
        // Distinct on a root entity is a no-op (documents are already distinct by _id) and stays on the
        // single-command path.
        using var db = CreateSeededContext(async: async);

        var deleted = async
            ? await db.Entities.Where(o => o.Status == "open").Distinct().ExecuteDeleteAsync()
            : db.Entities.Where(o => o.Status == "open").Distinct().ExecuteDelete();

        Assert.Equal(2, deleted);
        Assert.Equal(1, db.Entities.Count());
        Assert.Equal("closed", db.Entities.Single().Status);
    }

    [Fact]
    public void ExecuteDelete_with_indexed_Where_throws_the_canonical_failure()
    {
        using var db = CreateSeededContext();

        // Queryable.Where(source, (item, index) => ...) is a different operator with different semantics.
        // It must be rejected cleanly, not admitted and then rendered with an unbound index parameter.
        // (In practice EF Core's own NavigationExpandingExpressionVisitor already rejects this overload for
        // every provider before the call ever reaches our classifier -- confirmed by probing the same
        // expression on a plain read. The assertions below still stand as regression coverage of the
        // end-to-end behavior; ClassifyBulkSource's definition-based matching is defence in depth for this
        // specific case, not what currently produces the rejection.)
        var ex = Assert.Throws<InvalidOperationException>(
            () => db.Entities.Where((o, i) => i == 0).ExecuteDelete());

        Assert.Contains("could not be translated", ex.Message);
        Assert.Equal(3, db.Entities.Count());
    }

    // No ExecuteDelete_with_Order test: EF Core normalizes Order()/OrderDescending() into OrderBy(x => x)/
    // OrderByDescending(x => x) during preprocessing (QueryableMethodNormalizingExpressionVisitor.
    // TryNormalizeOrderAndOrderDescending), unconditionally for every source type, before either bulk-operation
    // visitor ever sees the literal Order() call (confirmed by inspecting the captured expression chain
    // reaching ClassifyBulkSource -- what actually arrives there is already an OrderBy). So Order/OrderDescending
    // support is added to the classifier and BuildFilter for completeness and correctness, but these entries
    // are not reachable through the public API today unless that normalization is removed -- a test asserting
    // deletion here would pass without exercising the new code.

    // No ExecuteDelete_two_phase_on_standalone test: reaching the end-to-end path needs a standalone
    // (non-replica-set) deployment, and CI/local both run a replica set (atlas-local), so any test here would
    // be a permanently-skipped empty body that inflates the skip count while asserting nothing. The mapping
    // from a transaction-unsupported failure to the provider's actionable error is a pure function and is
    // covered server-free instead, on both of its arms and on the negatives that would let either arm widen,
    // by UnitTests/Storage/BulkTransactionErrorClassificationTests.

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteDelete_two_phase_logs_ExecutingBulkDelete_with_target_count(bool async)
    {
        var (loggerFactory, spyLogger) = SpyLoggerProvider.Create();
        using var diagnosticSpy = DiagnosticSourceSpy.Create();
        var collection = database.CreateCollection<Order>(
            nameof(ExecuteDelete_two_phase_logs_ExecutingBulkDelete_with_target_count), async);

        using (var seedDb = SingleEntityDbContext.Create(collection, ConfigureModel))
        {
            seedDb.AddRange(
                new Order { _id = ObjectId.GenerateNewId(), Status = "open", Quantity = 10 },
                new Order { _id = ObjectId.GenerateNewId(), Status = "open", Quantity = 20 },
                new Order { _id = ObjectId.GenerateNewId(), Status = "closed", Quantity = 30 });
            seedDb.SaveChanges();
        }

        using var db = SingleEntityDbContext.Create(collection, loggerFactory, ConfigureModel);

        // Two-phase path: OrderBy + Take triggers phase-1 id selection then phase-2 DeleteByIds.
        var deleted = async
            ? await db.Entities.OrderBy(o => o.Quantity).Take(2).ExecuteDeleteAsync()
            : db.Entities.OrderBy(o => o.Quantity).Take(2).ExecuteDelete();

        Assert.Equal(2, deleted);

        // Each phase is its own round trip with its own pair of events: the read of the target ids, then the write by _id.
        var readingMessage = spyLogger.GetBulkLogMessageByEventId(MongoEventId.ExecutingBulkDelete, "ReadTargets");
        Assert.Contains("Targets=-", readingMessage);
        var readMessage = spyLogger.GetBulkLogMessageByEventId(MongoEventId.ExecutedBulkDelete, "ReadTargets");
        Assert.Contains("Targets=2,", readMessage);
        Assert.Contains("Deleted=0", readMessage);

        var executingMessage = spyLogger.GetBulkLogMessageByEventId(MongoEventId.ExecutingBulkDelete, "WriteTargets");
        Assert.Contains("Executing Bulk Delete", executingMessage);
        Assert.Contains($"Collection='{collection.CollectionNamespace}'", executingMessage);
        Assert.Contains("Strategy=TwoPhase", executingMessage);
        Assert.Contains("Targets=2,", executingMessage);
        var executedMessage = spyLogger.GetBulkLogMessageByEventId(MongoEventId.ExecutedBulkDelete, "WriteTargets");
        Assert.Contains("Deleted=2", executedMessage);

        // Pin the DiagnosticSource payload too, not just the ILogger message: Strategy must be carried on the
        // event data itself (not re-derived from TargetCount), and the payload's own message generator must
        // render the same "Strategy=TwoPhase" text as the ILogger path above.
        var executingEventData = diagnosticSpy.Payloads.OfType<MongoBulkDeleteEventData>()
            .Single(e => e.TargetCount == 2 && e.DeleteCount == 0 && e.Command != null);
        Assert.Equal("TwoPhase", executingEventData.Strategy);
        Assert.Equal("WriteTargets", executingEventData.Phase);
        Assert.Contains("Strategy=TwoPhase", executingEventData.ToString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteDelete_two_phase_commits_inside_user_transaction(bool async)
    {
        using var db = CreateSeededContext(async: async);

        // Genuinely exercise the async transaction API on the async case (BeginTransactionAsync/CommitAsync),
        // not just the async delete call -- see the rollback twin above for the same reasoning.
        if (async)
        {
            using var tx = await db.Database.BeginTransactionAsync();
            // Two-phase runs on the ambient session; the provider must NOT commit the user's transaction.
            var deleted = await db.Entities.OrderBy(o => o.Quantity).Take(2).ExecuteDeleteAsync();
            Assert.Equal(2, deleted);
            await tx.CommitAsync();
        }
        else
        {
            using var tx = db.Database.BeginTransaction();
            // Two-phase runs on the ambient session; the provider must NOT commit the user's transaction.
            var deleted = db.Entities.OrderBy(o => o.Quantity).Take(2).ExecuteDelete();
            Assert.Equal(2, deleted);
            tx.Commit();
        }

        // Committed by the user: the two-phase delete persisted.
        Assert.Equal(1, db.Entities.Count());
        Assert.Equal(30, db.Entities.Single().Quantity);
    }

    private class LineItem
    {
        public int OrderId { get; set; }
        public int ProductId { get; set; }
        public string Status { get; set; } = null!;
        public int Quantity { get; set; }
    }

    private static readonly Action<ModelBuilder> ConfigureCompositeKeyModel = mb =>
    {
        // Composite primary key maps to a composite _id sub-document in MongoDB.
        mb.Entity<LineItem>().HasKey(e => new { e.OrderId, e.ProductId });
    };

    private SingleEntityDbContext<LineItem> CreateSeededCompositeKeyContext(
        bool? async = null, [CallerMemberName] string? collectionName = null)
    {
        // See the discriminator comment on CreateSeededContext above -- same collision, same fix.
        var collection = async is null
            ? database.CreateCollection<LineItem>(collectionName)
            : database.CreateCollection<LineItem>(collectionName, async);

        using (var seedDb = SingleEntityDbContext.Create(collection, ConfigureCompositeKeyModel))
        {
            seedDb.AddRange(
                new LineItem { OrderId = 1, ProductId = 1, Status = "open", Quantity = 10 },
                new LineItem { OrderId = 1, ProductId = 2, Status = "open", Quantity = 20 },
                new LineItem { OrderId = 2, ProductId = 1, Status = "closed", Quantity = 30 });
            seedDb.SaveChanges();
        }

        return SingleEntityDbContext.Create(collection, ConfigureCompositeKeyModel);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteDelete_two_phase_with_composite_key_deletes_targeted_rows(bool async)
    {
        using var db = CreateSeededCompositeKeyContext(async: async);

        // Two-phase on a composite-key entity: phase 1 must collect composite _id sub-documents,
        // phase 2 deletes by { _id: { $in: [ { OrderId, ProductId }, ... ] } }.
        var deleted = async
            ? await db.Entities.OrderBy(o => o.Quantity).Take(2).ExecuteDeleteAsync()
            : db.Entities.OrderBy(o => o.Quantity).Take(2).ExecuteDelete();

        Assert.Equal(2, deleted);
        var remaining = db.Entities.Single();
        Assert.Equal(30, remaining.Quantity);
    }
}

#endif
