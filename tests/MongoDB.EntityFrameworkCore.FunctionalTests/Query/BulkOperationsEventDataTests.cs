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

// The rendered log message is a convenience surface; MongoBulkDeleteEventData / MongoBulkUpdateEventData are
// the contract external DiagnosticSource subscribers actually consume. BulkOperationsCommandTests already pins
// the Command/LogSensitiveData redaction surface of the *Executing* events via the DiagnosticSource payload
// (Command_is_redacted_when_sensitive_logging_disabled and the *_command_is_gated_by_sensitive_data_logging
// theories). What no test in the suite checks is the *Executed* events: ExecuteDeleteTests and
// ExecuteUpdateTests assert their counts only by substring-matching the ILogger-rendered message
// ("Matched=2, Modified=2", "Deleted=7"), never the event-data properties themselves, and Strategy on the
// Executed event isn't even rendered into that message at all (see LogExecutedBulkDelete /
// LogExecutedBulkUpdate's format strings) -- so a DiagnosticSource-payload assertion is the *only* way to
// observe it. These tests close that gap.

#if !EF8

using System.Linq;
using Microsoft.EntityFrameworkCore;
using MongoDB.Bson;
using MongoDB.EntityFrameworkCore.Diagnostics;
using MongoDB.EntityFrameworkCore.FunctionalTests.Utilities;
using Xunit;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Query;

[XUnitCollection("QueryTests")]
public class BulkOperationsEventDataTests(TemporaryDatabaseFixture database)
    : IClassFixture<TemporaryDatabaseFixture>
{
    private class Order
    {
        public ObjectId _id { get; set; }
        public string Status { get; set; } = null!;
        public int Quantity { get; set; }
    }

    [Fact]
    public void Two_phase_update_event_data_carries_target_matched_and_modified_counts()
    {
        // Scoped tightly with `using`: DiagnosticSourceSpy subscribes to DiagnosticListener.AllListeners
        // process-wide, but records only payloads written on this test's async flow, so bulk operations of tests
        // running in parallel cannot pollute Payloads.
        using var diagnosticSpy = DiagnosticSourceSpy.Create();

        var collection = database.CreateCollection<Order>(
            nameof(Two_phase_update_event_data_carries_target_matched_and_modified_counts));
        collection.InsertMany(
        [
            new Order { _id = ObjectId.GenerateNewId(), Status = "open", Quantity = 1 },
            new Order { _id = ObjectId.GenerateNewId(), Status = "open", Quantity = 2 },
            new Order { _id = ObjectId.GenerateNewId(), Status = "closed", Quantity = 3 }
        ]);

        using var db = SingleEntityDbContext.Create(collection);

        // OrderBy + Take keeps this on the two-phase path (phase 1 harvests _ids, phase 2 updates by $in).
        var updated = db.Entities.OrderBy(o => o.Quantity).Take(2)
            .ExecuteUpdate(s => s.SetProperty(o => o.Status, "shipped"));

        Assert.Equal(2, updated);

        // Payloads is an unordered ConcurrentBag (see DiagnosticSourceSpy), so Executing and Executed events --
        // both MongoBulkUpdateEventData -- cannot be told apart by position or insertion order. Command is what
        // separates them regardless of counts: ExecutingBulkUpdate always passes a real rendered command string
        // (or "?" when sensitive logging is off -- never null), while ExecutedBulkUpdate always passes
        // command: null (it never carries a command at all -- see the Command doc on MongoBulkUpdateEventData
        // and the comment above its construction in MongoLoggerUpdateExtensions.ExecutedBulkUpdate). Filtering
        // on TargetCount/MatchedCount/ModifyCount instead would be ambiguous whenever an operation matches zero
        // documents, since both events would then report the same zeros.
        var executing = diagnosticSpy.Payloads.OfType<MongoBulkUpdateEventData>()
            .Where(e => e.Command is not null).ToList();

        // Exactly one Executing event fires per updateMany actually sent, and this operation's 2 target ids fit
        // in a single command (MongoBulkOperationExecutor's batch ceiling is 50,000 ids per command) -- so there
        // is exactly one here. This assertion depends on that: if a future change raises this fixture's id count
        // past the ceiling, N Executing events would fire (one per batch, each carrying only its own batch's
        // TargetCount) against the one Executed event carrying the run's totals -- Assert.Single would then
        // fail, and the fix is Assert.All + a sum, not raising the ceiling here (multi-batch cardinality is
        // already covered by ExecuteUpdate_two_phase_splits_phase_2_across_batches_inside_one_transaction).
        var executingEvent = Assert.Single(executing);
        Assert.Equal("TwoPhase", executingEvent.Strategy);
        Assert.Equal(2, executingEvent.TargetCount);

        var executedEvent = Assert.Single(
            diagnosticSpy.Payloads.OfType<MongoBulkUpdateEventData>(), e => e.Command is null);
        Assert.Equal("TwoPhase", executedEvent.Strategy);
        Assert.Null(executedEvent.TargetCount);
        Assert.Equal(2, executedEvent.MatchedCount);
        Assert.Equal(2, executedEvent.ModifyCount);
    }

    [Fact]
    public void Single_command_delete_executed_event_data_carries_the_delete_count_and_the_strategy()
    {
        using var diagnosticSpy = DiagnosticSourceSpy.Create();
        var (loggerFactory, _) = SpyLoggerProvider.Create();

        var collection = database.CreateCollection<Order>(
            nameof(Single_command_delete_executed_event_data_carries_the_delete_count_and_the_strategy));
        collection.InsertMany(
        [
            new Order { _id = ObjectId.GenerateNewId(), Status = "open", Quantity = 1 },
            new Order { _id = ObjectId.GenerateNewId(), Status = "open", Quantity = 2 },
            new Order { _id = ObjectId.GenerateNewId(), Status = "closed", Quantity = 3 }
        ]);

        using var db = SingleEntityDbContext.Create(collection, loggerFactory);

        // Where-only (no OrderBy/Take) stays on the single-command path.
        var deleted = db.Entities.Where(o => o.Status == "open").ExecuteDelete();

        Assert.Equal(2, deleted);

        // Same Command-based discrimination as above, applied to MongoBulkDeleteEventData; see that test for
        // why position/count-based filtering would be unsafe.
        var executedEvent = Assert.Single(
            diagnosticSpy.Payloads.OfType<MongoBulkDeleteEventData>(), e => e.Command is null);
        Assert.Equal("SingleCommand", executedEvent.Strategy);
        Assert.Null(executedEvent.TargetCount);
        Assert.Equal(2, executedEvent.DeleteCount);

        // Strategy reaches DiagnosticSource subscribers on the Executed event but not ILogger ones:
        // ExecutedBulkDelete's LoggerMessage.Define format string has no {strategy} placeholder (see
        // MongoLoggerUpdateExtensions.LogExecutedBulkDelete). That asymmetry is documented rather than
        // asserted -- the previous Assert.DoesNotContain("SingleCommand", executedMessage) here asserted the
        // *absence* of a feature, so it could never fail on a regression, only on someone improving the
        // diagnostics. The payload assertion above (Assert.Equal("SingleCommand", executedEvent.Strategy)) is
        // the check that actually protects anything: it fails if the payload stops carrying Strategy or
        // reverts to a hardcoded value.
    }
}

#endif
