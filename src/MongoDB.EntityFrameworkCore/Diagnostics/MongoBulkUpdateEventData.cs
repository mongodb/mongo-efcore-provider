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
using System.Diagnostics;
using Microsoft.EntityFrameworkCore.Diagnostics;
using MongoDB.Driver;

namespace MongoDB.EntityFrameworkCore.Diagnostics;

/// <summary>
/// A <see cref="DiagnosticSource" /> event payload class for EF bulk <c>ExecuteUpdate</c> events.
/// </summary>
/// <remarks>
/// See <see href="https://aka.ms/efcore-docs-diagnostics">Logging, events, and diagnostics</see> for more information and examples.
/// </remarks>
public class MongoBulkUpdateEventData : EventData
{
    /// <summary>
    /// Constructs the event payload as it was before the matched count, strategy and command were added. <see cref="MatchedCount"/>
    /// defaults to <paramref name="modifyCount"/> (the old payload did not carry it), <see cref="Strategy"/> is inferred from
    /// <paramref name="targetCount"/> (<see langword="null"/> means <c>SingleCommand</c>), <see cref="Command"/> is <see langword="null"/>
    /// and <see cref="LogSensitiveData"/> is <see langword="false"/>.
    /// </summary>
    /// <param name="eventDefinition">The event definition.</param>
    /// <param name="messageGenerator">A delegate that generates a log message for this event.</param>
    /// <param name="elapsed">The elapsed time (see <see cref="Elapsed"/>).</param>
    /// <param name="collectionNamespace">The <see cref="CollectionNamespace"/> being operated upon.</param>
    /// <param name="modifyCount">The number of documents whose stored values actually changed.</param>
    /// <param name="targetCount">The target count (see <see cref="TargetCount"/>).</param>
    public MongoBulkUpdateEventData(
        EventDefinitionBase eventDefinition,
        Func<EventDefinitionBase, EventData, string> messageGenerator,
        TimeSpan elapsed,
        CollectionNamespace collectionNamespace,
        long modifyCount,
        long? targetCount)
        : this(
            eventDefinition, messageGenerator, elapsed, collectionNamespace, modifyCount, targetCount, matchedCount: modifyCount,
            strategy: targetCount == null ? "SingleCommand" : "TwoPhase", command: null, logSensitiveData: false)
    {
    }

    /// <summary>
    /// Constructs the event payload. The first six parameters are those of the original constructor, in the same order.
    /// </summary>
    /// <param name="eventDefinition">The event definition.</param>
    /// <param name="messageGenerator">A delegate that generates a log message for this event.</param>
    /// <param name="elapsed">
    /// For <c>SingleCommand</c>, the time since immediately before the <c>updateMany</c> call (so on the
    /// <c>Executing</c> event this is effectively zero, and on <c>Executed</c> it is the driver round-trip time).
    /// For <c>TwoPhase</c>, the time since immediately before the phase-1 <c>_id</c>-harvesting read — so both
    /// the <c>Executing</c> and <c>Executed</c> events' elapsed include phase 1 as well as phase 2.
    /// </param>
    /// <param name="collectionNamespace">The <see cref="CollectionNamespace"/> being operated upon.</param>
    /// <param name="modifyCount">The number of documents modified by this bulk update operation.</param>
    /// <param name="targetCount">
    /// For a two-phase bulk update — the number of documents identified in phase one to be updated by
    /// <c>_id</c>; <see langword="null" /> for a single-command bulk update.
    /// </param>
    /// <param name="matchedCount">
    /// The number of documents matched — the value returned to the caller; <see cref="ModifyCount"/> is the
    /// genuinely-modified subset.
    /// </param>
    /// <param name="strategy">
    /// The execution strategy used for this operation — <c>SingleCommand</c> for a single
    /// <c>deleteMany</c>/<c>updateMany</c>, or <c>TwoPhase</c> for the transactional collect-<c>_id</c>s-then-act-by-<c>$in</c> path.
    /// </param>
    /// <param name="command">
    /// The rendered MongoDB command for this operation, or <c>"?"</c> when sensitive-data logging is disabled.
    /// A JSON document: the <c>updateMany</c> <c>filter</c> and <c>update</c>, preceded on the <c>TwoPhase</c>
    /// path by <c>phase1Pipeline</c> — the aggregation pipeline phase one used to collect the target <c>_id</c>s.
    /// <see langword="null" /> on the <c>Executed</c> event, which does not carry the command.
    /// </param>
    /// <param name="logSensitiveData">Whether sensitive-data logging was enabled when this event was raised.</param>
    public MongoBulkUpdateEventData(
        EventDefinitionBase eventDefinition,
        Func<EventDefinitionBase, EventData, string> messageGenerator,
        TimeSpan elapsed,
        CollectionNamespace collectionNamespace,
        long modifyCount,
        long? targetCount,
        long matchedCount,
        string strategy,
        string? command,
        bool logSensitiveData)
        : base(eventDefinition, messageGenerator)
    {
        Elapsed = elapsed;
        CollectionNamespace = collectionNamespace;
        ModifyCount = modifyCount;
        MatchedCount = matchedCount;
        TargetCount = targetCount;
        Strategy = strategy;
        Command = command;
        LogSensitiveData = logSensitiveData;
    }

    /// <summary>
    /// For <c>SingleCommand</c>, the time since immediately before the <c>updateMany</c> call (so on the
    /// <c>Executing</c> event this is effectively zero, and on <c>Executed</c> it is the driver round-trip time).
    /// For <c>TwoPhase</c>, the time since immediately before the phase-1 <c>_id</c>-harvesting read — so both
    /// the <c>Executing</c> and <c>Executed</c> events' <see cref="Elapsed"/> include phase 1 as well as phase 2.
    /// </summary>
    public TimeSpan Elapsed { get; }

    /// <summary>
    /// The <see cref="CollectionNamespace"/> being operated upon.
    /// </summary>
    public CollectionNamespace CollectionNamespace { get; }

    /// <summary>
    /// The number of documents modified by this bulk update operation.
    /// </summary>
    public long ModifyCount { get; }

    /// <summary>
    /// The number of documents matched — the value returned to the caller; <see cref="ModifyCount"/> is the
    /// genuinely-modified subset.
    /// </summary>
    public long MatchedCount { get; }

    /// <summary>
    /// For a two-phase bulk update — the number of target <c>_id</c>s in the <c>$in</c> filter of the single
    /// command <em>this event describes</em>; <see langword="null" /> for a single-command bulk update.
    /// </summary>
    /// <remarks>
    /// This is usually the total number of documents phase one identified, but not always: a two-phase operation
    /// whose phase one collects more <c>_id</c>s than fit in one command (the provider caps them so the command
    /// stays inside MongoDB's 16 MB BSON limit) is sent as several <c>updateMany</c> commands, and one
    /// <c>ExecutingBulkUpdate</c> event is raised per command, each carrying <em>its own</em> batch's share here
    /// rather than the phase-one total. So <c>N</c> <c>Executing</c> events pair with a single <c>Executed</c>
    /// event, and it is the <c>Executed</c> event's <see cref="MatchedCount"/>/<see cref="ModifyCount"/> — not
    /// any one <see cref="TargetCount"/> — that reports the operation as a whole. All such commands run inside
    /// the one transaction phase one opened, so they commit or abort together.
    /// </remarks>
    public long? TargetCount { get; }

    /// <summary>
    /// The execution strategy used for this operation — <c>SingleCommand</c> for a single
    /// <c>deleteMany</c>/<c>updateMany</c>, or <c>TwoPhase</c> for the transactional collect-<c>_id</c>s-then-act-by-<c>$in</c> path.
    /// </summary>
    public string Strategy { get; }

    /// <summary>
    /// The rendered MongoDB command for this operation, or <c>"?"</c> when sensitive-data logging is disabled.
    /// A JSON document: the <c>updateMany</c> <c>filter</c> and <c>update</c>, preceded on the <c>TwoPhase</c>
    /// path by <c>phase1Pipeline</c> — the aggregation pipeline phase one used to collect the target <c>_id</c>s.
    /// <see langword="null" /> on the <c>Executed</c> event, which does not carry the command.
    /// </summary>
    /// <remarks>
    /// The <c>phase1Pipeline</c> value is JSON <c>null</c> when the pipeline the driver actually sent is not
    /// available to report — it is read from the driver query provider's logged stages, so a provider that is
    /// not the MongoDB driver's, or a phase-1 query that has not executed, yields <c>null</c> rather than an
    /// empty stage array (which would wrongly read as "phase 1 sent no stages").
    /// </remarks>
    public string? Command { get; }

    /// <summary>
    /// Whether sensitive-data logging was enabled when this event was raised, and therefore whether
    /// <see cref="Command"/> carries the real command rather than <c>"?"</c>.
    /// </summary>
    /// <remarks>
    /// Always <see langword="false" /> on the <c>Executed</c> event regardless of the context's configuration:
    /// that event carries no <see cref="Command"/> (see its documentation), so there is nothing sensitive on the
    /// payload to flag, and reading the setting there would gratuitously trigger EF Core's one-shot
    /// <c>SensitiveDataLoggingEnabledWarning</c> from a path that discloses nothing. Read this flag as a
    /// property of <em>this payload</em>, not as a way to discover the context's configuration.
    /// </remarks>
    public bool LogSensitiveData { get; }
}

#endif
