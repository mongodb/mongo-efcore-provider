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
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Storage;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using MongoDB.Driver.Linq;
using MongoDB.EntityFrameworkCore.Diagnostics;
using MongoDB.EntityFrameworkCore.Query;

namespace MongoDB.EntityFrameworkCore.Storage;

/// <summary>
/// Executes a <see cref="MongoBulkPlan"/> (server-side <c>ExecuteDelete</c>/<c>ExecuteUpdate</c>): runs the
/// <c>deleteMany</c>/<c>updateMany</c> driver writes, orchestrates the two-phase transaction, materializes target
/// ids, and emits the bulk diagnostics events. Translation of the filter/update/target query is deferred to the
/// plan's delegates (owned by the query pipeline).
/// </summary>
internal static class MongoBulkOperationExecutor
{
    // Dispatch on the (strategy, kind) pair. A new MongoBulkStrategy (e.g. a future $merge path) adds an arm here;
    // the explicit-arms-plus-throw shape routes any unhandled combination to a loud failure rather than silently
    // falling through to single-command/delete.
    public static int Execute(QueryContext queryContext, MongoBulkPlan plan)
    {
        // Runs before anything else, including translation of the filter and setters, so with both an unsupported
        // setter and a System.Transactions scope the caller sees the scope error. No round trip has started, so no
        // Executing event is raised.
        MongoTransactionEnlistmentManager.EnsureNoAmbientTransaction();

        return (plan.Strategy, plan.Kind) switch
        {
            (MongoBulkStrategy.SingleCommand, MongoBulkOperationKind.Delete) => ExecuteDelete(queryContext, plan),
            (MongoBulkStrategy.SingleCommand, MongoBulkOperationKind.Update) => ExecuteUpdate(queryContext, plan),
            (MongoBulkStrategy.TwoPhase, MongoBulkOperationKind.Delete) => ExecuteTwoPhaseDelete(queryContext, plan),
            (MongoBulkStrategy.TwoPhase, MongoBulkOperationKind.Update) => ExecuteTwoPhaseUpdate(queryContext, plan),
            _ => throw new ArgumentOutOfRangeException(nameof(plan), $"Unsupported bulk plan: {plan.Strategy}/{plan.Kind}.")
        };
    }

    // One database round trip. Constructing it starts its clock. Executing() raises the Executing event, and exactly one of ExecutedRead,
    // ExecutedDelete, ExecutedUpdate or Failed must then close it, so a subscriber sees every Executing followed by one Executed or one
    // failure event and can time and attribute the failure to the round trip that was open.
    private sealed class RoundTrip(
        QueryContext queryContext, MongoBulkPlan plan, CollectionNamespace collectionNamespace, string phase, long? targetCount)
    {
        private readonly Stopwatch _stopwatch = Stopwatch.StartNew();
        private readonly string _strategy = plan.Strategy.ToString();

        public IDiagnosticsLogger<DbLoggerCategory.Update> Logger { get; } = GetUpdateLogger(queryContext);

        public void Executing(Func<string>? renderCommand)
        {
            if (plan.Kind == MongoBulkOperationKind.Delete)
            {
                Logger.ExecutingBulkDelete(_stopwatch.Elapsed, collectionNamespace, _strategy, phase, targetCount, renderCommand);
            }
            else
            {
                Logger.ExecutingBulkUpdate(_stopwatch.Elapsed, collectionNamespace, _strategy, phase, targetCount, renderCommand);
            }
        }

        // The ReadTargets round trip changes nothing: it reports how many ids it found.
        public void ExecutedRead(long idsFound)
        {
            if (plan.Kind == MongoBulkOperationKind.Delete)
            {
                Logger.ExecutedBulkDelete(_stopwatch.Elapsed, collectionNamespace, deleteCount: 0, _strategy, phase, idsFound);
            }
            else
            {
                Logger.ExecutedBulkUpdate(
                    _stopwatch.Elapsed, collectionNamespace, matchedCount: 0, modifyCount: 0, _strategy, phase, idsFound);
            }
        }

        public void ExecutedDelete(long deleted)
            => Logger.ExecutedBulkDelete(_stopwatch.Elapsed, collectionNamespace, deleted, _strategy, phase, targetCount);

        public void ExecutedUpdate(long matched, long modified)
            => Logger.ExecutedBulkUpdate(_stopwatch.Elapsed, collectionNamespace, matched, modified, _strategy, phase, targetCount);

        public void Failed(Exception exception)
        {
            if (plan.Kind == MongoBulkOperationKind.Delete)
            {
                Logger.BulkDeleteFailed(_stopwatch.Elapsed, collectionNamespace, _strategy, phase, targetCount, exception);
            }
            else
            {
                Logger.BulkUpdateFailed(_stopwatch.Elapsed, collectionNamespace, _strategy, phase, targetCount, exception);
            }
        }
    }

    public static Task<int> ExecuteAsync(QueryContext queryContext, MongoBulkPlan plan)
    {
        // A Task-returning method reports failure through the Task, not by throwing out of the call (see
        // ExecuteTwoPhaseUpdateAsync), so the ambient-transaction guard is turned into a faulted Task.
        try
        {
            MongoTransactionEnlistmentManager.EnsureNoAmbientTransaction();
        }
        catch (Exception exception)
        {
            return Task.FromException<int>(exception);
        }

        return (plan.Strategy, plan.Kind) switch
        {
            (MongoBulkStrategy.SingleCommand, MongoBulkOperationKind.Delete) => ExecuteDeleteAsync(queryContext, plan),
            (MongoBulkStrategy.SingleCommand, MongoBulkOperationKind.Update) => ExecuteUpdateAsync(queryContext, plan),
            (MongoBulkStrategy.TwoPhase, MongoBulkOperationKind.Delete) => ExecuteTwoPhaseDeleteAsync(queryContext, plan),
            (MongoBulkStrategy.TwoPhase, MongoBulkOperationKind.Update) => ExecuteTwoPhaseUpdateAsync(queryContext, plan),
            _ => throw new ArgumentOutOfRangeException(nameof(plan), $"Unsupported bulk plan: {plan.Strategy}/{plan.Kind}.")
        };
    }

    // ---- Single-command path: one deleteMany/updateMany, no transaction started here. ----
    //
    // One server command, but NOT atomic across documents: MongoDB guarantees atomicity per document only, so
    // concurrent readers can observe a partially-applied bulk op and a mid-operation failure leaves the documents
    // already written that way, with no rollback. Callers needing all-or-nothing semantics must open their own
    // transaction, which this path then joins (GetBulkCollectionAndSession picks up Database.CurrentTransaction).

    private static int ExecuteDelete(QueryContext queryContext, MongoBulkPlan plan)
    {
        var (collection, session) = GetBulkCollectionAndSession(queryContext, plan.CollectionName);
        var filter = plan.BuildFilter!(queryContext);

        var roundTrip = new RoundTrip(queryContext, plan, collection.CollectionNamespace, MongoBulkPhase.Command, targetCount: null);
        roundTrip.Executing(() => RenderBulkCommand(roundTrip.Logger, filter, update: null));

        DeleteResult result;
        try
        {
            result = session == null ? collection.DeleteMany(filter) : collection.DeleteMany(session, filter);
        }
        catch (Exception exception)
        {
            roundTrip.Failed(exception);
            throw;
        }

        roundTrip.ExecutedDelete(result.DeletedCount);
        return checked((int)result.DeletedCount);
    }

    private static async Task<int> ExecuteDeleteAsync(QueryContext queryContext, MongoBulkPlan plan)
    {
        var (collection, session) = GetBulkCollectionAndSession(queryContext, plan.CollectionName);
        var filter = plan.BuildFilter!(queryContext);

        var roundTrip = new RoundTrip(queryContext, plan, collection.CollectionNamespace, MongoBulkPhase.Command, targetCount: null);
        roundTrip.Executing(() => RenderBulkCommand(roundTrip.Logger, filter, update: null));

        var cancellationToken = queryContext.CancellationToken;
        DeleteResult result;
        try
        {
            result = session == null
                ? await collection.DeleteManyAsync(filter, cancellationToken).ConfigureAwait(false)
                : await collection.DeleteManyAsync(session, filter, options: null, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            roundTrip.Failed(exception);
            throw;
        }

        roundTrip.ExecutedDelete(result.DeletedCount);
        return checked((int)result.DeletedCount);
    }

    private static int ExecuteUpdate(QueryContext queryContext, MongoBulkPlan plan)
    {
        var (collection, session) = GetBulkCollectionAndSession(queryContext, plan.CollectionName);
        var filter = plan.BuildFilter!(queryContext);
        var update = plan.BuildUpdate!(queryContext);

        var roundTrip = new RoundTrip(queryContext, plan, collection.CollectionNamespace, MongoBulkPhase.Command, targetCount: null);
        roundTrip.Executing(() => RenderBulkCommand(roundTrip.Logger, filter, update));

        UpdateResult result;
        try
        {
            result = session == null
                ? collection.UpdateMany(filter, update)
                : collection.UpdateMany(session, filter, update);
        }
        catch (Exception exception)
        {
            roundTrip.Failed(exception);
            throw;
        }

        roundTrip.ExecutedUpdate(result.MatchedCount, result.ModifiedCount);
        return checked((int)result.MatchedCount);
    }

    private static async Task<int> ExecuteUpdateAsync(QueryContext queryContext, MongoBulkPlan plan)
    {
        var (collection, session) = GetBulkCollectionAndSession(queryContext, plan.CollectionName);
        var filter = plan.BuildFilter!(queryContext);
        var update = plan.BuildUpdate!(queryContext);

        var roundTrip = new RoundTrip(queryContext, plan, collection.CollectionNamespace, MongoBulkPhase.Command, targetCount: null);
        roundTrip.Executing(() => RenderBulkCommand(roundTrip.Logger, filter, update));

        var cancellationToken = queryContext.CancellationToken;
        UpdateResult result;
        try
        {
            result = session == null
                ? await collection.UpdateManyAsync(filter, update, options: null, cancellationToken).ConfigureAwait(false)
                : await collection.UpdateManyAsync(session, filter, update, options: null, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            roundTrip.Failed(exception);
            throw;
        }

        roundTrip.ExecutedUpdate(result.MatchedCount, result.ModifiedCount);
        return checked((int)result.MatchedCount);
    }

    // ---- Two-phase path: collect target _ids inside a transaction, then act by { _id: { $in: ids } }. ----

    // Phase 1 is normally the expensive half, but each phase is its own round trip with its own Executing/Executed
    // (or failure) events: ReadTargets, then, only if it found ids, WriteTargets once per batch. Committing is not a
    // bulk round trip; a failed commit is reported by the transaction's own TransactionError.
    private static int ExecuteTwoPhaseDelete(QueryContext queryContext, MongoBulkPlan plan)
        => RunInBulkTransaction(queryContext, () =>
        {
            var targetIdQuery = plan.BuildTargetIdQuery!(queryContext);
            var ids = ReadTargets(queryContext, plan, targetIdQuery);
            return ids.Count == 0 ? 0 : DeleteByIds(queryContext, plan, ids, targetIdQuery);
        });

    private static Task<int> ExecuteTwoPhaseDeleteAsync(QueryContext queryContext, MongoBulkPlan plan)
        => RunInBulkTransactionAsync(queryContext, async () =>
        {
            var targetIdQuery = plan.BuildTargetIdQuery!(queryContext);
            var ids = await ReadTargetsAsync(queryContext, plan, targetIdQuery).ConfigureAwait(false);
            return ids.Count == 0 ? 0 : await DeleteByIdsAsync(queryContext, plan, ids, targetIdQuery).ConfigureAwait(false);
        });

    private static int ExecuteTwoPhaseUpdate(QueryContext queryContext, MongoBulkPlan plan)
    {
        // Built before the transaction: BuildUpdate is already wrapped in TranslateBulkOrThrow (CreateBulkPlan,
        // Query side), so an unsupported setter is a translation error here and must not be reported as a
        // transaction problem, nor cost a transaction round trip. This does mean translation now always runs,
        // even when phase 1 later finds nothing to update -- a deliberate trade: failing fast with the correct
        // error beats silently skipping translation on an empty match.
        //
        // This also runs ahead of RunInBulkTransaction's RequireBulkSession check, so with both an invalid
        // setter AND a foreign (non-MongoDB) ambient transaction, the caller now sees the setter's translation
        // error rather than "requires a MongoDB transaction". That ordering is intentional, not incidental: the
        // setter is a static property of the query the caller wrote and will fail identically no matter what
        // transaction (if any) it eventually runs under, so surfacing it first is at least as informative, and
        // it's the same "translate before touching the transaction" precedence this task establishes for the
        // standalone-deployment case.
        var update = plan.BuildUpdate!(queryContext);

        return RunInBulkTransaction(queryContext, () =>
        {
            var targetIdQuery = plan.BuildTargetIdQuery!(queryContext);
            var ids = ReadTargets(queryContext, plan, targetIdQuery);
            return ids.Count == 0 ? 0 : UpdateByIds(queryContext, plan, ids, update, targetIdQuery);
        });
    }

    private static async Task<int> ExecuteTwoPhaseUpdateAsync(QueryContext queryContext, MongoBulkPlan plan)
    {
        // See ExecuteTwoPhaseUpdate: built before the transaction for the same reason. This method must stay
        // `async` (rather than returning RunInBulkTransactionAsync's task directly) so that a synchronous
        // BuildUpdate failure here surfaces as a faulted Task, matching ExecuteTwoPhaseDeleteAsync and every
        // other *Async method in this class -- not as an exception thrown directly out of the method call,
        // which would violate the Task-returning-method convention its caller (and EF Core's async query
        // pipeline) relies on.
        var update = plan.BuildUpdate!(queryContext);

        return await RunInBulkTransactionAsync(queryContext, async () =>
        {
            var targetIdQuery = plan.BuildTargetIdQuery!(queryContext);
            var ids = await ReadTargetsAsync(queryContext, plan, targetIdQuery).ConfigureAwait(false);
            return ids.Count == 0
                ? 0
                : await UpdateByIdsAsync(queryContext, plan, ids, update, targetIdQuery).ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    // ---- Phase 2 batching. ----
    //
    // Phase 1 can harvest an unbounded number of ids -- the caller's own predicate decides how many -- so phase 2
    // splits them across several `{ _id: { $in: [...] } }` commands instead of building one filter out of all of
    // them. Two real ceilings motivate this: MongoDB's 16 MB per-command BSON limit (a single $in of roughly 500k
    // ObjectIds reaches it, and the command is then rejected outright), and the query-planning cost a very large
    // $in carries even well below that limit.
    //
    // Batching does not weaken atomicity: every batch is issued on the same session/transaction phase 1 already
    // opened (GetBulkCollectionAndSession reads it from Database.CurrentTransaction), so all batches commit or
    // abort together and no observer sees a partially-applied bulk operation. It buys no relief from
    // transactionLifetimeLimitSeconds (60 s by default, spanning both phases including client-side time) -- more
    // round trips inside the one transaction can only make that limit easier to reach, not harder.
    private const int DefaultMaxIdsPerBulkCommand = 50_000;

    // Test seam storage for OverrideMaxIdsPerBulkCommand below. AsyncLocal rather than a plain static: FunctionalTests runs test
    // collections in parallel, and a process-wide override would shrink the batch size of unrelated tests running at the same time.
    private static readonly AsyncLocal<int?> MaxIdsPerBulkCommandOverrideValue = new();

    // The ceiling actually applied. Outside a test it is always DefaultMaxIdsPerBulkCommand.
    private static int MaxIdsPerBulkCommand => MaxIdsPerBulkCommandOverrideValue.Value ?? DefaultMaxIdsPerBulkCommand;

    // Test seam for the ceiling. `internal`, so it is not part of the public surface (see AGENTS.md: internal
    // changes are never breaking changes) and reaches only the test assemblies via InternalsVisibleTo; there is
    // deliberately no public or options-level knob, because the value is a property of MongoDB's command limit
    // rather than something an application should tune.
    //
    // 50,000 ids is far more than any test can reasonably seed, so without this the batching loop could only ever
    // be observed running a single batch -- indistinguishable from the unbatched code it replaces. The returned
    // scope restores the previous value on Dispose, so a `using` puts it back even when the test fails or throws.
    // The override applies only to the calling async flow, so tests running in parallel do not see each other's.
    internal static IDisposable OverrideMaxIdsPerBulkCommand(int maxIdsPerBulkCommand)
        => new MaxIdsPerBulkCommandOverride(maxIdsPerBulkCommand);

    private sealed class MaxIdsPerBulkCommandOverride : IDisposable
    {
        private readonly int? _previous;

        public MaxIdsPerBulkCommandOverride(int maxIdsPerBulkCommand)
        {
            // A non-positive batch size would make BatchIds loop forever, so reject it here rather than hang.
            if (maxIdsPerBulkCommand < 1)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(maxIdsPerBulkCommand), maxIdsPerBulkCommand, "The batch size must be at least 1.");
            }

            _previous = MaxIdsPerBulkCommandOverrideValue.Value;
            MaxIdsPerBulkCommandOverrideValue.Value = maxIdsPerBulkCommand;
        }

        public void Dispose()
            => MaxIdsPerBulkCommandOverrideValue.Value = _previous;
    }

    // Yields consecutive slices of at most batchSize ids, in order. batchSize is a required parameter rather than
    // read from MaxIdsPerBulkCommand in here so that the arithmetic can be unit-tested server-free at a small size
    // (UnitTests/Storage/BulkIdBatchingTests.cs); the four callers below all pass MaxIdsPerBulkCommand.
    //
    // An empty list yields no batches. The two-phase callers already short-circuit on ids.Count == 0 before
    // reaching phase 2, so that never happens in practice, but it is the sane behaviour either way: it sends no
    // command rather than one that can only match nothing.
    internal static IEnumerable<List<BsonValue>> BatchIds(List<BsonValue> ids, int batchSize)
    {
        for (var start = 0; start < ids.Count; start += batchSize)
        {
            yield return ids.GetRange(start, Math.Min(batchSize, ids.Count - start));
        }
    }

    // Phase 1: the round trip that reads the _id of every target. It has no command to report up front (the pipeline is only known once
    // the query has run, and is part of the phase-2 command), so its Executing event carries none. By now the query has been built, so a
    // failure here is the driver's lazy translation or the read itself.
    private static List<BsonValue> ReadTargets(QueryContext queryContext, MongoBulkPlan plan, IQueryable<BsonDocument> targetIdQuery)
    {
        var (collection, _) = GetBulkCollectionAndSession(queryContext, plan.CollectionName);
        var roundTrip = new RoundTrip(queryContext, plan, collection.CollectionNamespace, MongoBulkPhase.ReadTargets, targetCount: null);
        roundTrip.Executing(renderCommand: null);

        List<BsonValue> ids;
        try
        {
            ids = MaterializeIds(queryContext, targetIdQuery, plan.WrapTargetIdTranslationFailure!);
        }
        catch (Exception exception)
        {
            roundTrip.Failed(exception);
            throw;
        }

        roundTrip.ExecutedRead(ids.Count);
        return ids;
    }

    private static async Task<List<BsonValue>> ReadTargetsAsync(
        QueryContext queryContext, MongoBulkPlan plan, IQueryable<BsonDocument> targetIdQuery)
    {
        var (collection, _) = GetBulkCollectionAndSession(queryContext, plan.CollectionName);
        var roundTrip = new RoundTrip(queryContext, plan, collection.CollectionNamespace, MongoBulkPhase.ReadTargets, targetCount: null);
        roundTrip.Executing(renderCommand: null);

        List<BsonValue> ids;
        try
        {
            ids = await MaterializeIdsAsync(
                queryContext, targetIdQuery, plan.WrapTargetIdTranslationFailure!, queryContext.CancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            roundTrip.Failed(exception);
            throw;
        }

        roundTrip.ExecutedRead(ids.Count);
        return ids;
    }

    // Phase 2: one round trip (one Executing/Executed pair) per batch of ids. Each batch's Command repeats phase 1's
    // pipeline (targetIdQuery is passed to every RenderBulkCommand call), which is the accurate report: phase 1 ran
    // once, and the ids it harvested feed every batch. That does mean the pipeline is re-rendered once per batch when
    // a listener is attached, but only trivially so -- RenderPhaseOnePipeline just wraps the stages the driver already
    // captured in LoggedStages, so the repeat costs one BsonArray allocation per batch and no re-translation.
    private static int DeleteByIds(
        QueryContext queryContext, MongoBulkPlan plan, List<BsonValue> ids,
        IQueryable<BsonDocument> targetIdQuery)
    {
        var (collection, session) = GetBulkCollectionAndSession(queryContext, plan.CollectionName);

        long deleted = 0;
        foreach (var batch in BatchIds(ids, MaxIdsPerBulkCommand))
        {
            var filter = Builders<BsonDocument>.Filter.In("_id", batch);
            var roundTrip = new RoundTrip(queryContext, plan, collection.CollectionNamespace, MongoBulkPhase.WriteTargets, batch.Count);
            roundTrip.Executing(() => RenderBulkCommand(roundTrip.Logger, filter, update: null, targetIdQuery));

            DeleteResult result;
            try
            {
                result = session == null ? collection.DeleteMany(filter) : collection.DeleteMany(session, filter);
            }
            catch (Exception exception)
            {
                roundTrip.Failed(exception);
                throw;
            }

            roundTrip.ExecutedDelete(result.DeletedCount);
            deleted += result.DeletedCount;
        }

        // Checked: ExecuteDelete's contract returns int, so a total past int.MaxValue must throw rather than
        // silently wrap into a negative or nonsensical count.
        return checked((int)deleted);
    }

    private static async Task<int> DeleteByIdsAsync(
        QueryContext queryContext, MongoBulkPlan plan, List<BsonValue> ids,
        IQueryable<BsonDocument> targetIdQuery)
    {
        var (collection, session) = GetBulkCollectionAndSession(queryContext, plan.CollectionName);
        var cancellationToken = queryContext.CancellationToken;

        long deleted = 0;
        foreach (var batch in BatchIds(ids, MaxIdsPerBulkCommand))
        {
            var filter = Builders<BsonDocument>.Filter.In("_id", batch);
            var roundTrip = new RoundTrip(queryContext, plan, collection.CollectionNamespace, MongoBulkPhase.WriteTargets, batch.Count);
            roundTrip.Executing(() => RenderBulkCommand(roundTrip.Logger, filter, update: null, targetIdQuery));

            DeleteResult result;
            try
            {
                result = session == null
                    ? await collection.DeleteManyAsync(filter, cancellationToken).ConfigureAwait(false)
                    : await collection.DeleteManyAsync(session, filter, options: null, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                roundTrip.Failed(exception);
                throw;
            }

            roundTrip.ExecutedDelete(result.DeletedCount);
            deleted += result.DeletedCount;
        }

        return checked((int)deleted);
    }

    private static int UpdateByIds(
        QueryContext queryContext, MongoBulkPlan plan, List<BsonValue> ids, UpdateDefinition<BsonDocument> update,
        IQueryable<BsonDocument> targetIdQuery)
    {
        var (collection, session) = GetBulkCollectionAndSession(queryContext, plan.CollectionName);

        long matched = 0;
        foreach (var batch in BatchIds(ids, MaxIdsPerBulkCommand))
        {
            var filter = Builders<BsonDocument>.Filter.In("_id", batch);
            var roundTrip = new RoundTrip(queryContext, plan, collection.CollectionNamespace, MongoBulkPhase.WriteTargets, batch.Count);
            roundTrip.Executing(() => RenderBulkCommand(roundTrip.Logger, filter, update, targetIdQuery));

            UpdateResult result;
            try
            {
                result = session == null
                    ? collection.UpdateMany(filter, update)
                    : collection.UpdateMany(session, filter, update);
            }
            catch (Exception exception)
            {
                roundTrip.Failed(exception);
                throw;
            }

            roundTrip.ExecutedUpdate(result.MatchedCount, result.ModifiedCount);
            matched += result.MatchedCount;
        }

        // See DeleteByIds for why this is checked.
        return checked((int)matched);
    }

    private static async Task<int> UpdateByIdsAsync(
        QueryContext queryContext, MongoBulkPlan plan, List<BsonValue> ids, UpdateDefinition<BsonDocument> update,
        IQueryable<BsonDocument> targetIdQuery)
    {
        var (collection, session) = GetBulkCollectionAndSession(queryContext, plan.CollectionName);
        var cancellationToken = queryContext.CancellationToken;

        long matched = 0;
        foreach (var batch in BatchIds(ids, MaxIdsPerBulkCommand))
        {
            var filter = Builders<BsonDocument>.Filter.In("_id", batch);
            var roundTrip = new RoundTrip(queryContext, plan, collection.CollectionNamespace, MongoBulkPhase.WriteTargets, batch.Count);
            roundTrip.Executing(() => RenderBulkCommand(roundTrip.Logger, filter, update, targetIdQuery));

            UpdateResult result;
            try
            {
                result = session == null
                    ? await collection.UpdateManyAsync(filter, update, options: null, cancellationToken).ConfigureAwait(false)
                    : await collection.UpdateManyAsync(session, filter, update, options: null, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                roundTrip.Failed(exception);
                throw;
            }

            roundTrip.ExecutedUpdate(result.MatchedCount, result.ModifiedCount);
            matched += result.MatchedCount;
        }

        return checked((int)matched);
    }

    // wrapTranslationFailure covers a second throw site the driver's LINQ provider can hit: some unsupported
    // shapes (e.g. a GroupBy subquery inside a Where predicate) aren't rejected when documents (the IQueryable
    // built by BuildTargetIdQuery, already wrapped for build-time failures) is constructed, only once it is
    // enumerated here -- see ExecuteUpdate_two_phase_wraps_a_translation_failure_thrown_during_phase_1_materialization
    // for the reproducer that pinned this. The catch is deliberately narrow: this performs real I/O inside the
    // caller's transaction (a `find`), unlike TranslateBulkOrThrow's build-time sites which only ever run pure
    // C# expression-tree translation. A broad "not InvalidOperationException" filter here would also catch
    // OperationCanceledException/TaskCanceledException from a cancelled ExecuteUpdateAsync/ExecuteDeleteAsync
    // (breaking the cancellation contract) and driver/server failures unrelated to translation (WriteConflict,
    // SnapshotUnavailable, MongoExecutionTimeoutException, connection/topology errors, ...), mislabelling all of
    // them as "could not be translated". ExpressionNotSupportedException is the exception the reproducer actually
    // observed the driver's LINQ provider throw at this site; only that type is mapped, everything else propagates
    // unchanged (including cancellation).
    //
    // The try wraps GetEnumerator() specifically, not the loop body: MongoDB.Driver.Linq.Linq3Implementation's
    // MongoQuery<TDocument,TOutput>.GetEnumerator() translates and sends the query eagerly (calling its own
    // Execute()) and returns an enumerator over an already-fetched result, so that is where translation
    // failures for this shape actually surface -- confirmed by the reproducer's stack trace, which shows
    // GetEnumerator() -> Execute() directly beneath this method, with no intervening MoveNext(). A plain
    // `foreach` would implicitly call GetEnumerator() outside of any try, so it cannot be used here.
    private static List<BsonValue> MaterializeIds(
        QueryContext queryContext,
        IQueryable<BsonDocument> documents,
        Func<Exception, QueryContext, InvalidOperationException> wrapTranslationFailure)
    {
        IEnumerator<BsonDocument> enumerator;
        try
        {
            enumerator = documents.GetEnumerator();
        }
        catch (ExpressionNotSupportedException exception)
        {
            throw wrapTranslationFailure(exception, queryContext);
        }

        using (enumerator)
        {
            var ids = new List<BsonValue>();
            while (enumerator.MoveNext())
            {
                ids.Add(enumerator.Current["_id"]);
            }

            return ids;
        }
    }

    private static async Task<List<BsonValue>> MaterializeIdsAsync(
        QueryContext queryContext,
        IQueryable<BsonDocument> documents,
        Func<Exception, QueryContext, InvalidOperationException> wrapTranslationFailure,
        CancellationToken cancellationToken)
    {
        // See MaterializeIds: the catch is deliberately narrow to ExpressionNotSupportedException so that
        // cancellation and genuine driver/server failures propagate unchanged rather than being mislabelled as
        // a translation failure. Streamed the same way as the sync path (ToCursorAsync + MoveNextAsync rather
        // than ToListAsync into a List<BsonDocument>) so peak memory here is one cursor batch plus the ids, not
        // every matched document. ToCursorAsync is the translation-triggering call: MongoQuery<TDocument,TOutput>.
        // ToCursorAsync translates the expression tree synchronously and only then hands off to the driver's I/O
        // (confirmed in the driver source -- ToListAsync itself is implemented as ToCursorAsync followed by
        // cursor.ToListAsync), so it is the async counterpart of the sync path's GetEnumerator() and belongs in
        // the try for the same reason. The MoveNextAsync loop that follows only performs getMore I/O against an
        // already-translated pipeline and cannot itself throw ExpressionNotSupportedException, so -- like the
        // sync path's `using (enumerator)` block -- it stays outside the try.
        IAsyncCursor<BsonDocument> cursor;
        try
        {
            cursor = await ((IAsyncCursorSource<BsonDocument>)documents)
                .ToCursorAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (ExpressionNotSupportedException exception)
        {
            throw wrapTranslationFailure(exception, queryContext);
        }

        using (cursor)
        {
            // No capacity hint: ToListAsync used to hand us a count for free, but streaming means the count is
            // unknown until the cursor is drained. Guessing high would waste more memory than List<T>'s
            // doubling growth costs, so this trades that hint for the bounded peak memory above.
            var ids = new List<BsonValue>();
            while (await cursor.MoveNextAsync(cancellationToken).ConfigureAwait(false))
            {
                foreach (var document in cursor.Current)
                {
                    ids.Add(document["_id"]);
                }
            }

            return ids;
        }
    }

    // ---- Transaction orchestration. Phase 1 (read) and phase 2 (write) share one transaction so they observe a
    // single snapshot. If the user already opened one we join it (and never commit it). Otherwise we auto-start one,
    // commit on success, abort on failure. AutoTransactionBehavior.Never means "I manage transactions" — refuse to
    // auto-start. database.BeginTransaction() routes through MongoTransactionManager -> MongoTransaction, so
    // commit/rollback logging and the transaction id are preserved. ----

    // Two-phase correctness depends on phase 1 and phase 2 sharing one transaction: phase 2 filters on _id
    // alone and never re-evaluates the user's predicate, so isolation is what stops it acting on a document
    // that no longer matches. The session is read from CurrentTransaction with an `as MongoTransaction` cast,
    // which yields null for any other IDbContextTransaction implementation — and a null session means both
    // phases quietly run outside the transaction. Fail closed instead.
    private static IClientSessionHandle RequireBulkSession(DatabaseFacade database)
        => (database.CurrentTransaction as MongoTransaction)?.Session
           ?? throw new InvalidOperationException(
               "This bulk delete or update requires a MongoDB transaction, but the ambient transaction on this "
               + "DbContext is not a MongoDB transaction with an active session. Open the transaction with "
               + "Database.BeginTransaction() on a MongoDB-backed context.");

    private static int RunInBulkTransaction(QueryContext queryContext, Func<int> body)
    {
        var database = queryContext.Context.Database;
        if (database.CurrentTransaction != null)
        {
            // Validate the ambient transaction is usable before running either phase; we join it and never
            // commit it, because the caller owns it.
            RequireBulkSession(database);
            return body();
        }

        if (database.AutoTransactionBehavior == AutoTransactionBehavior.Never)
        {
            throw NoAutoTransactionError();
        }

        // Transaction startup gets its own try so that only startup failures are mapped to
        // StandaloneTransactionError. Failures from the body -- including translation failures raised when
        // phase 1 or the update document is built or materialized (some of that now happens before this method
        // is even called; see ExecuteTwoPhaseUpdate) -- must propagate with their own message rather than being
        // relabelled as "this deployment does not support transactions".
        IDbContextTransaction transaction;
        try
        {
            transaction = database.BeginTransaction();
        }
        catch (Exception exception) when (MapBulkTransactionFailure(exception) is { } mapped)
        {
            throw mapped;
        }

        try
        {
            var result = body();
            transaction.Commit();
            return result;
        }
        catch (Exception exception)
        {
            SafeRollback(transaction);

            // A body-side failure is re-mapped to StandaloneTransactionError only when it matches
            // IsTransactionsUnsupported's narrow, message-specific classification -- e.g. "Transaction numbers
            // are only allowed on a replica set member or mongos", a *server* error returned to a command
            // carrying a txnNumber, which (unlike the client-side "does not support transactions" NotSupportedException
            // arm 1 above catches at BeginTransaction) can only be observed once a transaction has actually
            // started, i.e. from here. This cannot swallow a translation failure the way a broader classifier
            // could: every canonical translation failure produced anywhere in the bulk path (BuildBulkTranslationFailure/
            // TranslateBulkOrThrow, Query side) is an InvalidOperationException, and IsTransactionsUnsupported only
            // matches MongoException/NotSupportedException — so this re-map and the fact that phase-1's own catch
            // (MaterializeIds) only ever produces InvalidOperationException are independently safe, not just
            // safe together by luck.
            if (MapBulkTransactionFailure(exception) is { } mapped)
            {
                throw mapped;
            }

            throw;
        }
        finally
        {
            transaction.Dispose();
        }
    }

    private static async Task<int> RunInBulkTransactionAsync(QueryContext queryContext, Func<Task<int>> body)
    {
        var database = queryContext.Context.Database;
        if (database.CurrentTransaction != null)
        {
            // Validate the ambient transaction is usable before running either phase; we join it and never
            // commit it, because the caller owns it.
            RequireBulkSession(database);
            return await body().ConfigureAwait(false);
        }

        if (database.AutoTransactionBehavior == AutoTransactionBehavior.Never)
        {
            throw NoAutoTransactionError();
        }

        var cancellationToken = queryContext.CancellationToken;

        // See RunInBulkTransaction: transaction startup gets its own try so that only startup failures are
        // mapped to StandaloneTransactionError.
        IDbContextTransaction transaction;
        try
        {
            transaction = await database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (MapBulkTransactionFailure(exception) is { } mapped)
        {
            throw mapped;
        }

        try
        {
            var result = await body().ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return result;
        }
        catch (Exception exception)
        {
            await SafeRollbackAsync(transaction).ConfigureAwait(false);

            // See RunInBulkTransaction: re-map to StandaloneTransactionError only for IsTransactionsUnsupported's
            // narrow match; every other body-side failure, including a cancellation or a canonical translation
            // failure (always InvalidOperationException, which IsTransactionsUnsupported never matches),
            // propagates unchanged.
            if (MapBulkTransactionFailure(exception) is { } mapped)
            {
                throw mapped;
            }

            throw;
        }
        finally
        {
            await transaction.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static void SafeRollback(IDbContextTransaction transaction)
    {
        try
        {
            transaction.Rollback();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // A failed or non-transactional session may not be rollback-able; the original error wins. The
            // transaction is never durable while uncommitted, so the worst case is that the server reclaims it
            // at transactionLifetimeLimitSeconds.
        }
    }

    // Deliberately takes no CancellationToken: this runs on the failure path, and when the failure *is*
    // cancellation, passing the caller's already-cancelled token here means the abortTransaction command gets
    // dropped before it ever reaches the wire (the driver's pre-flight cancellation check short-circuits the
    // write), while the driver still marks the transaction Aborted client-side regardless -- which also disables
    // the driver's own dispose-time retry. Net effect: the transaction looks cleaned up locally but was never
    // actually aborted on the server, and lingers until transactionLifetimeLimitSeconds. Using
    // CancellationToken.None here ensures the abort attempt actually reaches the server.
    private static async Task SafeRollbackAsync(IDbContextTransaction transaction)
    {
        try
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // See SafeRollback.
        }
    }

    // Both messages below name the two operator groups that can trigger the two-phase path (paging and an
    // 'OfType' type filter) rather than deriving the cause from the plan, so they must be kept in sync with
    // ClassifyBulkSource (Query) by hand whenever a new operator is admitted as two-phase -- these messages
    // were wrong for one release each in opposite directions (narrowed to "paging" only, then invalidated
    // again by OfType's addition) before this fix. A plan-derived cause (e.g. MongoBulkPlan carrying the
    // operator name(s) that forced two-phase) would remove that hand-sync requirement, but is not built here.
    private static InvalidOperationException NoAutoTransactionError()
        => new(
            "This bulk delete or update uses paging ('Skip'/'Take') or an 'OfType' type filter, which the MongoDB "
            + "provider executes as a two-phase operation requiring a transaction. The context's AutoTransactionBehavior "
            + "is 'Never', so open an explicit transaction (Database.BeginTransaction) around the call.");

    private static InvalidOperationException StandaloneTransactionError(Exception inner)
        => new(
            "This bulk delete or update uses paging ('Skip'/'Take') or an 'OfType' type filter, which the MongoDB "
            + "provider executes as a two-phase operation requiring a transaction. The current MongoDB deployment "
            + "does not support multi-document transactions (a replica set or sharded cluster is required).", inner);

    // Multi-document transactions are rejected when the deployment doesn't support them, and the failure surfaces
    // in two shapes, matched by two arms below: (1) the provider's own transaction startup (MongoTransaction.Start)
    // intercepts the driver's "Standalone servers do not support transactions." and rethrows a NotSupportedException
    // whose message contains "does not support transactions"; (2) a "Transaction numbers are only allowed on a
    // replica set member or mongos" message on any MongoException — in practice this is usually a raw driver
    // MongoCommandException with code 20 (IllegalOperation), but that's just the concrete subtype the driver throws
    // for this message; there is no separate check on the error code. Match conservatively, on message content
    // rather than on error code alone, so unrelated failures — including other IllegalOperation errors raised
    // inside a transaction — propagate untouched.
    //
    // Earlier releases also matched any MongoCommandException with code 20. Checked against standalone mongod 5.0,
    // 6.0, 7.0 and 8.0: a two-phase ExecuteUpdate/ExecuteDelete always fails at shape (1), because the driver refuses
    // StartTransaction on a standalone before sending anything; and every command the server itself rejects for
    // carrying a transaction number (insert, find and update in a transaction, a retryable write) fails with code 20
    // and the shape (2) message. So no standalone rejection depends on the bare code-20 match.
    internal static bool IsTransactionsUnsupported(Exception exception)
        => (exception is MongoException
            && exception.Message.Contains("Transaction numbers are only allowed", StringComparison.Ordinal))
           || (exception is NotSupportedException
               && exception.Message.Contains("does not support transactions", StringComparison.Ordinal));

    // The single decision point for "is this failure the deployment refusing multi-document transactions, and
    // if so what do we throw instead": all four sites around a two-phase bulk transaction (sync/async ×
    // startup/body) call this rather than pairing the predicate with the error construction by hand.
    //
    // Returns null -- rather than the original exception, as a total Exception -> Exception mapping would --
    // so the callers can keep using a bare `throw;` for the unmapped case. Rethrowing the argument would reset
    // its stack trace, which on the body-side path is the only record of where inside phase 1 or phase 2 the
    // failure actually came from.
    internal static InvalidOperationException? MapBulkTransactionFailure(Exception exception)
        => IsTransactionsUnsupported(exception) ? StandaloneTransactionError(exception) : null;

    private static (IMongoCollection<BsonDocument> collection, IClientSessionHandle? session) GetBulkCollectionAndSession(
        QueryContext queryContext, string collectionName)
    {
        var collection = queryContext.Context.GetService<IMongoClientWrapper>().GetCollection<BsonDocument>(collectionName);
        var session = (queryContext.Context.Database.CurrentTransaction as MongoTransaction)?.Session;
        return (collection, session);
    }

    // Bulk operations bypass SaveChanges, so MongoDatabaseWrapper's bulk-write logging never fires for them.
    // The Update-category logger is supplied by MongoQueryContextFactory, matching how the read path gets
    // its query logger — rather than resolving it from the context's service provider per execution.
    private static IDiagnosticsLogger<DbLoggerCategory.Update> GetUpdateLogger(QueryContext queryContext)
        => ((MongoQueryContext)queryContext).UpdateLogger;

    // Renders the command for diagnostics. Command content includes predicate values and the values being
    // written, so it is gated on ShouldLogSensitiveData() exactly like MQL is on the read path — see
    // Diagnostics/AGENTS.md ("Redaction is single-pointed"). Callers pass this as a `() => RenderBulkCommand(...)`
    // thunk rather than calling it eagerly: ExecutingBulkDelete/ExecutingBulkUpdate only invoke it when an ILogger
    // or DiagnosticSource subscriber actually needs the value, so an operation nobody is listening to never pays
    // for walking the FilterDefinition/UpdateDefinition tree (or, with sensitive logging on, serializing it).
    //
    // On the two-phase path the caller also passes targetIdQuery, phase 1's id-harvesting query, so that the one
    // Command value describes both halves of the operation: `{ phase1Pipeline: [...], filter: ..., update: ... }`.
    // Phase 1 is rendered here, behind this method's single early return, rather than by a separate helper with
    // its own ShouldLogSensitiveData() check — one gate decides whether any MQL is disclosed, which is what makes
    // the closed-gate assertions in BulkOperationsCommandTests cover phase 1 for free.
    private static string RenderBulkCommand(
        IDiagnosticsLogger<DbLoggerCategory.Update> logger,
        FilterDefinition<BsonDocument> filter,
        UpdateDefinition<BsonDocument>? update,
        IQueryable<BsonDocument>? targetIdQuery = null)
    {
        if (!logger.ShouldLogSensitiveData())
        {
            return "?";
        }

        var registry = BsonSerializer.SerializerRegistry;
        var documentSerializer = registry.GetSerializer<BsonDocument>();
        var rendered = new BsonDocument();

        if (targetIdQuery != null)
        {
            rendered.Add("phase1Pipeline", RenderPhaseOnePipeline(targetIdQuery));
        }

        rendered.Add("filter", filter.Render(new RenderArgs<BsonDocument>(documentSerializer, registry)));

        if (update != null)
        {
            rendered.Add("update", update.Render(new RenderArgs<BsonDocument>(documentSerializer, registry)));
        }

        return rendered.ToJson();
    }

    // The stages the driver rendered and sent for phase 1 — LoggedStages is the same BsonDocument[] the aggregate
    // command carried, and is the source the read path's MQL logging uses too (MongoLoggerExtensions.ExecutedMqlQuery),
    // so this reports the pipeline that actually ran rather than a re-translation of it. It is populated once the
    // query has executed, which it always has by the time phase 2 logs: phase 2 only runs after phase 1
    // materialized at least one id. Null (not-yet-executed, or a provider that isn't the driver's) is reported as
    // JSON null rather than throwing or as an empty pipeline, because this is a diagnostics path and an empty
    // stage array would read as "phase 1 sent no stages".
    private static BsonValue RenderPhaseOnePipeline(IQueryable<BsonDocument> targetIdQuery)
        => (targetIdQuery.Provider as IMongoQueryProvider)?.LoggedStages is { } stages
            ? new BsonArray(stages)
            : BsonNull.Value;
}

#endif
