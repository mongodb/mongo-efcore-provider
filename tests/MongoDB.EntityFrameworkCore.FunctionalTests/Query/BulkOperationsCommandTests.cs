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

// Pins the command the bulk path actually sends. Counts and before/after state cannot distinguish a
// correct $set from one written to the wrong element, which is what these assertions are for.
// Command content is sensitive, so it only appears when EnableSensitiveDataLogging is on — these tests
// opt in explicitly and one asserts the redacted default. At least one test also asserts the
// DiagnosticSource payload's Command property directly, not just its appearance in the ILogger message.
//
// RenderBulkCommand is called from eight places (SingleCommand/TwoPhase x Delete/Update x sync/async), and the
// two-phase filter (Builders<BsonDocument>.Filter.In over harvested _ids) is not a trivial repeat of the
// single-command filter (the plan's pre-rendered FilterDefinition) — so the closed-gate assertion, the one this
// task exists to protect, is exercised for every one of the eight combinations below, via the
// *_command_is_gated_by_sensitive_data_logging theories.

#if !EF8

using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.EntityFrameworkCore.Diagnostics;
using MongoDB.EntityFrameworkCore.FunctionalTests.Utilities;
using Xunit;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Query;

[XUnitCollection("QueryTests")]
public class BulkOperationsCommandTests(TemporaryDatabaseFixture database)
    : IClassFixture<TemporaryDatabaseFixture>
{
    private class Order
    {
        public ObjectId _id { get; set; }
        public string Status { get; set; } = null!;
        public int Quantity { get; set; }
    }

    [Fact]
    public void Single_command_delete_logs_its_filter_when_sensitive_logging_enabled()
    {
        var (loggerFactory, spyLogger) = SpyLoggerProvider.Create();
        var collection = database.CreateCollection<Order>(
            nameof(Single_command_delete_logs_its_filter_when_sensitive_logging_enabled));
        collection.InsertOne(new Order { _id = ObjectId.GenerateNewId(), Status = "open", Quantity = 1 });

        using var db = SingleEntityDbContext.Create(
            collection, loggerFactory: loggerFactory, sensitiveDataLogging: true);

        db.Entities.Where(o => o.Status == "open").ExecuteDelete();

        var executing = spyLogger.GetLogMessageByEventId(MongoEventId.ExecutingBulkDelete);
        Assert.Contains("Strategy=SingleCommand", executing);
        Assert.Contains("\"Status\" : \"open\"", executing);
    }

    [Fact]
    public void Command_is_redacted_when_sensitive_logging_disabled()
    {
        var (loggerFactory, spyLogger) = SpyLoggerProvider.Create();
        using var diagnosticSpy = DiagnosticSourceSpy.Create();
        var collection = database.CreateCollection<Order>(nameof(Command_is_redacted_when_sensitive_logging_disabled));
        collection.InsertOne(new Order { _id = ObjectId.GenerateNewId(), Status = "open", Quantity = 1 });

        using var db = SingleEntityDbContext.Create(collection, loggerFactory: loggerFactory);

        db.Entities.Where(o => o.Status == "open").ExecuteDelete();

        // Surface 1: the ILogger message.
        var executing = spyLogger.GetLogMessageByEventId(MongoEventId.ExecutingBulkDelete);
        Assert.Contains("Command=?", executing);
        Assert.DoesNotContain("\"Status\"", executing);

        // Surface 2 and 3: the DiagnosticSource payload's Command property, and whatever EventData.ToString()
        // renders — both must also show the redacted placeholder, not the real filter, when the gate is closed.
        var executingEventData = diagnosticSpy.Payloads.OfType<MongoBulkDeleteEventData>()
            .Single(e => e.TargetCount == null && e.DeleteCount == 0);
        Assert.False(executingEventData.LogSensitiveData);
        Assert.Equal("?", executingEventData.Command);
        Assert.Contains("Command=?", executingEventData.ToString());
        Assert.DoesNotContain("open", executingEventData.ToString());
    }

    [Fact]
    public void Update_logs_its_set_document()
    {
        var (loggerFactory, spyLogger) = SpyLoggerProvider.Create();
        var collection = database.CreateCollection<Order>(nameof(Update_logs_its_set_document));
        collection.InsertOne(new Order { _id = ObjectId.GenerateNewId(), Status = "open", Quantity = 1 });

        using var db = SingleEntityDbContext.Create(
            collection, loggerFactory: loggerFactory, sensitiveDataLogging: true);

        db.Entities.Where(o => o.Status == "open").ExecuteUpdate(s => s.SetProperty(o => o.Status, "shipped"));

        var executing = spyLogger.GetLogMessageByEventId(MongoEventId.ExecutingBulkUpdate);
        Assert.Contains("$set", executing);
        Assert.Contains("\"Status\" : \"shipped\"", executing);
    }

    [Fact]
    public void Update_command_uses_the_property_element_name_when_it_has_a_custom_mapping()
    {
        void ConfigureCustomElementNameModel(ModelBuilder mb)
            => mb.Entity<Order>().Property(o => o.Status).HasElementName("state");

        var (loggerFactory, _) = SpyLoggerProvider.Create();
        using var diagnosticSpy = DiagnosticSourceSpy.Create();
        var collection = database.CreateCollection<Order>(
            nameof(Update_command_uses_the_property_element_name_when_it_has_a_custom_mapping));

        // Seed through the EF context (not a raw driver InsertOne) so the document is stored under the
        // custom element name "state", matching how the ExecuteUpdate's own Where(Status == "open") filter
        // (built via the same entity serializer) will look it up.
        using (var seedDb = SingleEntityDbContext.Create(collection, ConfigureCustomElementNameModel))
        {
            seedDb.Add(new Order { _id = ObjectId.GenerateNewId(), Status = "open", Quantity = 1 });
            seedDb.SaveChanges();
        }

        using var db = SingleEntityDbContext.Create(
            collection, loggerFactory: loggerFactory, sensitiveDataLogging: true,
            modelBuilderAction: ConfigureCustomElementNameModel);

        db.Entities.Where(o => o.Status == "open").ExecuteUpdate(s => s.SetProperty(o => o.Status, "shipped"));

        // Switching the $set key from GetElementName() to GetSetElementKey() (EF-361) must not change what
        // gets written for an ordinary property that happens to have a custom element name: the $set document
        // must key on the mapped element ("state"), never the CLR property name ("Status").
        //
        // Coverage note: for any non-composite-key property (this one included), GetPropertySerializationInfo's
        // ElementPath is null, so GetSetElementKey falls back to ElementName — the same value GetElementName()
        // returns. The pre-EF-361 code would therefore have produced this exact "state" key too, and would pass
        // this test unchanged. This test pins the correct, currently-reachable behaviour and would catch a
        // future regression that keys on property.Name instead of the mapped element; it does NOT distinguish
        // the GetElementName() -> GetSetElementKey() migration, and does NOT exercise the ElementPath-joining
        // (composite-primary-key path) branch at all — that branch is unreachable by design (see
        // GetSetElementKey's <remarks>) and is not covered by any test.
        var executingEventData = diagnosticSpy.Payloads.OfType<MongoBulkUpdateEventData>()
            .Single(e => e.TargetCount == null && e.MatchedCount == 0 && e.ModifyCount == 0);
        Assert.NotNull(executingEventData.Command);
        Assert.Contains("\"state\" : \"shipped\"", executingEventData.Command);
        Assert.DoesNotContain("\"Status\"", executingEventData.Command);
    }

    [Fact]
    public void Update_command_on_diagnostic_source_payload_carries_the_rendered_set_document()
    {
        var (loggerFactory, _) = SpyLoggerProvider.Create();
        using var diagnosticSpy = DiagnosticSourceSpy.Create();
        var collection = database.CreateCollection<Order>(
            nameof(Update_command_on_diagnostic_source_payload_carries_the_rendered_set_document));
        collection.InsertOne(new Order { _id = ObjectId.GenerateNewId(), Status = "open", Quantity = 1 });

        using var db = SingleEntityDbContext.Create(
            collection, loggerFactory: loggerFactory, sensitiveDataLogging: true);

        db.Entities.Where(o => o.Status == "open").ExecuteUpdate(s => s.SetProperty(o => o.Status, "shipped"));

        // Assert the payload's Command property directly — not merely its appearance in the rendered message —
        // so a regression that renders a correct message but a wrong/omitted payload is caught.
        var executingEventData = diagnosticSpy.Payloads.OfType<MongoBulkUpdateEventData>()
            .Single(e => e.TargetCount == null && e.MatchedCount == 0 && e.ModifyCount == 0);
        Assert.True(executingEventData.LogSensitiveData);
        Assert.NotNull(executingEventData.Command);
        Assert.Contains("filter", executingEventData.Command);
        Assert.Contains("update", executingEventData.Command);
        Assert.Contains("$set", executingEventData.Command);
        Assert.Contains("open", executingEventData.Command);
        Assert.Contains("shipped", executingEventData.Command);
    }

    // ---- Closed-gate coverage for every RenderBulkCommand call site (strategy x kind x sync/async). Each theory
    // below drives its combination twice — once with sensitive-data logging off (the invariant this task exists
    // to protect: Command must be exactly "?"), once with it on (Command must carry the real rendered command) —
    // against freshly-seeded collections so the two runs don't interfere. ----

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SingleCommandDelete_command_is_gated_by_sensitive_data_logging(bool async)
    {
        var closed = await RunDeleteAndCaptureExecutingEventAsync(
            database.CreateCollection<Order>(nameof(SingleCommandDelete_command_is_gated_by_sensitive_data_logging), async, "closed"),
            sensitiveDataLogging: false,
            async db => await ExecuteDeleteAsync(db, async),
            e => e.TargetCount == null && e.DeleteCount == 0);
        Assert.False(closed.LogSensitiveData);
        Assert.Equal("?", closed.Command);

        var open = await RunDeleteAndCaptureExecutingEventAsync(
            database.CreateCollection<Order>(nameof(SingleCommandDelete_command_is_gated_by_sensitive_data_logging), async, "open"),
            sensitiveDataLogging: true,
            async db => await ExecuteDeleteAsync(db, async),
            e => e.TargetCount == null && e.DeleteCount == 0);
        Assert.True(open.LogSensitiveData);
        Assert.NotNull(open.Command);
        Assert.Contains("open", open.Command);

        static async Task ExecuteDeleteAsync(SingleEntityDbContext<Order> db, bool async)
        {
            db.Add(new Order { _id = ObjectId.GenerateNewId(), Status = "open", Quantity = 1 });
            db.SaveChanges();

            _ = async
                ? await db.Entities.Where(o => o.Status == "open").ExecuteDeleteAsync()
                : db.Entities.Where(o => o.Status == "open").ExecuteDelete();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SingleCommandUpdate_command_is_gated_by_sensitive_data_logging(bool async)
    {
        var closed = await RunUpdateAndCaptureExecutingEventAsync(
            database.CreateCollection<Order>(nameof(SingleCommandUpdate_command_is_gated_by_sensitive_data_logging), async, "closed"),
            sensitiveDataLogging: false,
            async db => await ExecuteUpdateAsync(db, async),
            e => e.TargetCount == null && e.MatchedCount == 0 && e.ModifyCount == 0);
        Assert.False(closed.LogSensitiveData);
        Assert.Equal("?", closed.Command);

        var open = await RunUpdateAndCaptureExecutingEventAsync(
            database.CreateCollection<Order>(nameof(SingleCommandUpdate_command_is_gated_by_sensitive_data_logging), async, "open"),
            sensitiveDataLogging: true,
            async db => await ExecuteUpdateAsync(db, async),
            e => e.TargetCount == null && e.MatchedCount == 0 && e.ModifyCount == 0);
        Assert.True(open.LogSensitiveData);
        Assert.NotNull(open.Command);
        Assert.Contains("$set", open.Command);
        Assert.Contains("shipped", open.Command);

        static async Task ExecuteUpdateAsync(SingleEntityDbContext<Order> db, bool async)
        {
            db.Add(new Order { _id = ObjectId.GenerateNewId(), Status = "open", Quantity = 1 });
            db.SaveChanges();

            _ = async
                ? await db.Entities.Where(o => o.Status == "open").ExecuteUpdateAsync(s => s.SetProperty(o => o.Status, "shipped"))
                : db.Entities.Where(o => o.Status == "open").ExecuteUpdate(s => s.SetProperty(o => o.Status, "shipped"));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TwoPhaseDelete_command_is_gated_by_sensitive_data_logging(bool async)
    {
        var closed = await RunDeleteAndCaptureExecutingEventAsync(
            database.CreateCollection<Order>(nameof(TwoPhaseDelete_command_is_gated_by_sensitive_data_logging), async, "closed"),
            sensitiveDataLogging: false,
            async db => await ExecuteTwoPhaseDeleteAsync(db, async),
            e => e.TargetCount == 2 && e.DeleteCount == 0 && e.Command != null);
        Assert.False(closed.LogSensitiveData);
        Assert.Equal("?", closed.Command);

        var open = await RunDeleteAndCaptureExecutingEventAsync(
            database.CreateCollection<Order>(nameof(TwoPhaseDelete_command_is_gated_by_sensitive_data_logging), async, "open"),
            sensitiveDataLogging: true,
            async db => await ExecuteTwoPhaseDeleteAsync(db, async),
            e => e.TargetCount == 2 && e.DeleteCount == 0 && e.Command != null);
        Assert.True(open.LogSensitiveData);
        Assert.NotNull(open.Command);
        // Phase 2's filter is always { _id: { $in: [...] } } — built from the harvested ids, not the
        // single-command path's pre-rendered FilterDefinition — so this is genuinely distinct coverage.
        Assert.Contains("_id", open.Command);
        Assert.Contains("$in", open.Command);
        // The open-gate command also carries phase 1's pipeline, including its { $project: { _id: 1 } } stage.
        // Asserting it here (rather than only in Two_phase_delete_projects_only_the_id_in_phase_one, which is
        // sync-only) covers the async path: the pipeline is read from the driver provider's LoggedStages, which
        // ExecuteAsync populates separately from Execute.
        Assert.Contains("$project", open.Command);

        static async Task ExecuteTwoPhaseDeleteAsync(SingleEntityDbContext<Order> db, bool async)
        {
            db.AddRange(
                new Order { _id = ObjectId.GenerateNewId(), Status = "open", Quantity = 10 },
                new Order { _id = ObjectId.GenerateNewId(), Status = "open", Quantity = 20 },
                new Order { _id = ObjectId.GenerateNewId(), Status = "closed", Quantity = 30 });
            db.SaveChanges();

            _ = async
                ? await db.Entities.OrderBy(o => o.Quantity).Take(2).ExecuteDeleteAsync()
                : db.Entities.OrderBy(o => o.Quantity).Take(2).ExecuteDelete();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TwoPhaseUpdate_command_is_gated_by_sensitive_data_logging(bool async)
    {
        var closed = await RunUpdateAndCaptureExecutingEventAsync(
            database.CreateCollection<Order>(nameof(TwoPhaseUpdate_command_is_gated_by_sensitive_data_logging), async, "closed"),
            sensitiveDataLogging: false,
            async db => await ExecuteTwoPhaseUpdateAsync(db, async),
            e => e.TargetCount == 2 && e.MatchedCount == 0 && e.ModifyCount == 0 && e.Command != null);
        Assert.False(closed.LogSensitiveData);
        Assert.Equal("?", closed.Command);

        var open = await RunUpdateAndCaptureExecutingEventAsync(
            database.CreateCollection<Order>(nameof(TwoPhaseUpdate_command_is_gated_by_sensitive_data_logging), async, "open"),
            sensitiveDataLogging: true,
            async db => await ExecuteTwoPhaseUpdateAsync(db, async),
            e => e.TargetCount == 2 && e.MatchedCount == 0 && e.ModifyCount == 0 && e.Command != null);
        Assert.True(open.LogSensitiveData);
        Assert.NotNull(open.Command);
        Assert.Contains("_id", open.Command);
        Assert.Contains("$in", open.Command);
        Assert.Contains("$set", open.Command);
        Assert.Contains("archived", open.Command);
        // See TwoPhaseDelete_command_is_gated_by_sensitive_data_logging: also covers phase 1's pipeline on the
        // async path.
        Assert.Contains("$project", open.Command);
        Assert.True(open.Elapsed > TimeSpan.Zero);

        static async Task ExecuteTwoPhaseUpdateAsync(SingleEntityDbContext<Order> db, bool async)
        {
            db.AddRange(
                new Order { _id = ObjectId.GenerateNewId(), Status = "open", Quantity = 10 },
                new Order { _id = ObjectId.GenerateNewId(), Status = "open", Quantity = 20 },
                new Order { _id = ObjectId.GenerateNewId(), Status = "closed", Quantity = 30 });
            db.SaveChanges();

            _ = async
                ? await db.Entities.OrderBy(o => o.Quantity).Take(2).ExecuteUpdateAsync(s => s.SetProperty(o => o.Status, "archived"))
                : db.Entities.OrderBy(o => o.Quantity).Take(2).ExecuteUpdate(s => s.SetProperty(o => o.Status, "archived"));
        }
    }

    [Fact]
    public void Two_phase_delete_projects_only_the_id_in_phase_one()
    {
        var (loggerFactory, spyLogger) = SpyLoggerProvider.Create();
        using var diagnosticSpy = DiagnosticSourceSpy.Create();
        var collection = database.CreateCollection<Order>(nameof(Two_phase_delete_projects_only_the_id_in_phase_one));
        collection.InsertMany(
        [
            new Order { _id = ObjectId.GenerateNewId(), Status = "open", Quantity = 1 },
            new Order { _id = ObjectId.GenerateNewId(), Status = "open", Quantity = 2 }
        ]);

        using var db = SingleEntityDbContext.Create(
            collection, loggerFactory: loggerFactory, sensitiveDataLogging: true);

        db.Entities.OrderBy(o => o.Quantity).Take(1).ExecuteDelete();

        // A two-phase operation raises the Executing event twice: once for the ReadTargets round trip (no command of
        // its own yet) and once for the WriteTargets batch that carries the by-_id filter with the pipeline.
        var executing = spyLogger.GetBulkLogMessageByEventId(MongoEventId.ExecutingBulkDelete, "WriteTargets");
        Assert.Contains("Strategy=TwoPhase", executing);
        Assert.Contains("$project", executing);

        // A two-phase Command is one JSON document carrying both halves: the pipeline phase 1 actually sent
        // (the driver's own rendered stages) and phase 2's filter. Parsing it rather than substring-matching
        // pins three things at once -- that the composite value is well-formed JSON, that the projection is
        // exactly { _id: 1 }, and that it is the *last* stage. Position matters: appended after
        // $match/$sort/$limit it cannot change which documents phase 1 selects, and in particular cannot strip
        // a discriminator before an OfType filter applies (see BuildIdDocumentQuery, and
        // BulkOperationsInheritanceTests.ExecuteDelete_with_OfType_phase1_query_carries_the_discriminator_filter_on_the_wire).
        var command = diagnosticSpy.Payloads.OfType<MongoBulkDeleteEventData>()
            .Single(e => e.TargetCount == 1 && e.DeleteCount == 0 && e.Command != null).Command;
        Assert.NotNull(command);
        var phaseOnePipeline = BsonDocument.Parse(command)["phase1Pipeline"].AsBsonArray;
        Assert.Equal(new BsonDocument("$project", new BsonDocument("_id", 1)), phaseOnePipeline.Last());
    }

    // The server's error quotes the offending key ("dup key: { Quantity: 5 }"): like the command, it is logged only with sensitive logging on.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Failed_bulk_update_logs_the_server_error_message_only_with_sensitive_logging(bool async)
    {
        foreach (var sensitive in new[] { false, true })
        {
            var (loggerFactory, spyLogger) = SpyLoggerProvider.Create();
            var collection = database.CreateCollection<Order>(
                nameof(Failed_bulk_update_logs_the_server_error_message_only_with_sensitive_logging) + async + sensitive);
            collection.InsertMany(
            [
                new Order { _id = ObjectId.GenerateNewId(), Status = "open", Quantity = 1 },
                new Order { _id = ObjectId.GenerateNewId(), Status = "open", Quantity = 2 }
            ]);
            collection.Indexes.CreateOne(
                new CreateIndexModel<Order>(
                    Builders<Order>.IndexKeys.Ascending(o => o.Quantity), new CreateIndexOptions { Unique = true }));
            using var db = SingleEntityDbContext.Create(collection, loggerFactory, sensitiveDataLogging: sensitive);

            await Assert.ThrowsAnyAsync<Exception>(
                async () => _ = async
                    ? await db.Entities.ExecuteUpdateAsync(s => s.SetProperty(o => o.Quantity, 5))
                    : db.Entities.ExecuteUpdate(s => s.SetProperty(o => o.Quantity, 5)));

            var failed = spyLogger.GetLogMessageByEventId(MongoEventId.BulkUpdateFailed);
            Assert.Equal(LogLevel.Error, spyLogger.GetLogRecordByEventId(MongoEventId.BulkUpdateFailed).LogLevel);
            Assert.Contains("Bulk Update failed", failed);
            Assert.Contains("Phase=Command", failed);
            if (sensitive)
            {
                Assert.Contains("dup key", failed);
            }
            else
            {
                Assert.DoesNotContain("dup key", failed);
                Assert.DoesNotContain("Quantity", failed);
            }
        }
    }

    [Fact]
    public void Executing_events_do_not_render_the_command_when_nobody_is_listening()
    {
        // The Executing events take a `() => RenderBulkCommand(...)` thunk and must not invoke it when no
        // ILogger is enabled and no DiagnosticSource subscriber is attached — an operation nobody is listening
        // to should not pay for walking the filter/update tree, and now also for rendering phase 1's pipeline.
        // Nothing observable changes if that laziness regresses, so the only way to pin it is to drive the
        // logger extension directly with a thunk that counts its own invocations; a real ExecuteDelete cannot
        // tell the two apart.
        //
        // A spy belonging to another test, running in parallel on another flow, must not count as a listener
        // here. Created inside Task.Run, it is not this test's current spy, which is the situation a concurrent
        // test is in.
        using var otherTestsSpy = Task.Run(DiagnosticSourceSpy.Create).GetAwaiter().GetResult();
        var collection = database.CreateCollection<Order>(
            nameof(Executing_events_do_not_render_the_command_when_nobody_is_listening));
        using var db = SingleEntityDbContext.Create(collection);
        var updateLogger = db.GetService<IDiagnosticsLogger<DbLoggerCategory.Update>>();

        var renderCount = 0;

        updateLogger.ExecutingBulkDelete(
            TimeSpan.Zero, collection.CollectionNamespace, "TwoPhase", "Command", targetCount: 1,
            () => { renderCount++; return "{ }"; });
        updateLogger.ExecutingBulkUpdate(
            TimeSpan.Zero, collection.CollectionNamespace, "TwoPhase", "Command", targetCount: 1,
            () => { renderCount++; return "{ }"; });

        Assert.Equal(0, renderCount);
    }

    private static async Task<MongoBulkDeleteEventData> RunDeleteAndCaptureExecutingEventAsync(
        IMongoCollection<Order> collection,
        bool sensitiveDataLogging,
        Func<SingleEntityDbContext<Order>, Task> action,
        Func<MongoBulkDeleteEventData, bool> isExecutingEvent)
    {
        var (loggerFactory, _) = SpyLoggerProvider.Create();
        using var diagnosticSpy = DiagnosticSourceSpy.Create();
        using var db = SingleEntityDbContext.Create(
            collection, loggerFactory: loggerFactory, sensitiveDataLogging: sensitiveDataLogging);

        await action(db);

        return diagnosticSpy.Payloads.OfType<MongoBulkDeleteEventData>().Single(isExecutingEvent);
    }

    private static async Task<MongoBulkUpdateEventData> RunUpdateAndCaptureExecutingEventAsync(
        IMongoCollection<Order> collection,
        bool sensitiveDataLogging,
        Func<SingleEntityDbContext<Order>, Task> action,
        Func<MongoBulkUpdateEventData, bool> isExecutingEvent)
    {
        var (loggerFactory, _) = SpyLoggerProvider.Create();
        using var diagnosticSpy = DiagnosticSourceSpy.Create();
        using var db = SingleEntityDbContext.Create(
            collection, loggerFactory: loggerFactory, sensitiveDataLogging: sensitiveDataLogging);

        await action(db);

        return diagnosticSpy.Payloads.OfType<MongoBulkUpdateEventData>().Single(isExecutingEvent);
    }
}

#endif
