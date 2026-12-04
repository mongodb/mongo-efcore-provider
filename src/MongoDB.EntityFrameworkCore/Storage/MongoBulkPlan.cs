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
using Microsoft.EntityFrameworkCore.Query;
using MongoDB.Bson;
using MongoDB.Driver;

namespace MongoDB.EntityFrameworkCore.Storage;

/// <summary>
/// Whether a bulk operation deletes or updates documents.
/// </summary>
internal enum MongoBulkOperationKind
{
    Delete,
    Update
}

/// <summary>
/// How a bulk operation is executed: a single command with no transaction of its own, or the transactional
/// two-phase (collect target <c>_id</c>s, then act by <c>$in</c>) strategy. Note that "single command" is not
/// "atomic across documents" — MongoDB guarantees atomicity per document only.
/// </summary>
internal enum MongoBulkStrategy
{
    SingleCommand,
    TwoPhase
}

/// <summary>
/// The values of <c>Phase</c> on the bulk operation event data: the database round trip an event describes.
/// </summary>
internal static class MongoBulkPhase
{
    /// <summary>The one server command of a <see cref="MongoBulkStrategy.SingleCommand"/> operation.</summary>
    public const string Command = "Command";

    /// <summary>The read that collects the target <c>_id</c>s of a <see cref="MongoBulkStrategy.TwoPhase"/> operation.</summary>
    public const string ReadTargets = "ReadTargets";

    /// <summary>One batch of writes by <c>_id</c> of a <see cref="MongoBulkStrategy.TwoPhase"/> operation.</summary>
    public const string WriteTargets = "WriteTargets";
}

/// <summary>
/// Compile-time plan describing a bulk <c>ExecuteDelete</c>/<c>ExecuteUpdate</c> operation, produced by the query
/// pipeline and consumed by <see cref="MongoBulkOperationExecutor"/> at execution time. The delegates defer the
/// (runtime, parameter-dependent) translation of the filter / update / target-id query to the Query area while the
/// executor owns the driver writes, transaction orchestration, and diagnostics.
/// <para>
/// Exactly one delegate set is populated per (<see cref="Strategy"/>, <see cref="Kind"/>) combination:
/// <list type="bullet">
/// <item>(<see cref="MongoBulkStrategy.SingleCommand"/>, <see cref="MongoBulkOperationKind.Delete"/>) → <see cref="BuildFilter"/></item>
/// <item>(<see cref="MongoBulkStrategy.SingleCommand"/>, <see cref="MongoBulkOperationKind.Update"/>) → <see cref="BuildFilter"/> + <see cref="BuildUpdate"/></item>
/// <item>(<see cref="MongoBulkStrategy.TwoPhase"/>, <see cref="MongoBulkOperationKind.Delete"/>) → <see cref="BuildTargetIdQuery"/> + <see cref="WrapTargetIdTranslationFailure"/></item>
/// <item>(<see cref="MongoBulkStrategy.TwoPhase"/>, <see cref="MongoBulkOperationKind.Update"/>) → <see cref="BuildTargetIdQuery"/> + <see cref="WrapTargetIdTranslationFailure"/> + <see cref="BuildUpdate"/></item>
/// </list>
/// </para>
/// </summary>
internal sealed class MongoBulkPlan
{
    /// <summary>Whether this operation deletes or updates documents.</summary>
    public required MongoBulkOperationKind Kind { get; init; }

    /// <summary>The execution strategy: a single command, or the transactional two-phase strategy.</summary>
    public required MongoBulkStrategy Strategy { get; init; }

    /// <summary>The MongoDB collection the operation targets.</summary>
    public required string CollectionName { get; init; }

    /// <summary>Builds the server-side filter for a single-command operation. <see langword="null"/> for two-phase.</summary>
    public Func<QueryContext, FilterDefinition<BsonDocument>>? BuildFilter { get; init; }

    /// <summary>Builds the server-side update. <see langword="null"/> for deletes.</summary>
    public Func<QueryContext, UpdateDefinition<BsonDocument>>? BuildUpdate { get; init; }

    /// <summary>Builds the phase-1 read query yielding the target documents. <see langword="null"/> for single-command.</summary>
    public Func<QueryContext, IQueryable<BsonDocument>>? BuildTargetIdQuery { get; init; }

    /// <summary>
    /// Maps a translation failure thrown while <em>materializing</em> <see cref="BuildTargetIdQuery"/> to EF's
    /// canonical non-query translation-failure exception. The MongoDB driver's LINQ provider does not translate
    /// every unsupported shape when the query is built (e.g. a <c>GroupBy</c> subquery inside a <c>Where</c>
    /// predicate throws only once the executor enumerates the result) — so a translation failure can surface
    /// from the executor's materialization loop rather than from invoking <see cref="BuildTargetIdQuery"/>
    /// itself. The message text still needs <c>nonQuery.SourceQuery.CapturedExpression</c>, which only the
    /// query pipeline has, so this delegate is built there (in lockstep with the equivalent wrapping already
    /// applied around <see cref="BuildTargetIdQuery"/> itself for build-time failures) and merely invoked by
    /// <see cref="MongoBulkOperationExecutor"/> around materialization. Typed as returning
    /// <see cref="InvalidOperationException"/> (rather than the base <see cref="Exception"/>) so the executor's
    /// narrow catch — which must only intercept the specific driver exception type the materialization
    /// reproducer demonstrates, never a cancellation or a genuine driver/network/transaction failure — is
    /// statically guaranteed to produce the canonical type, not just some replacement exception.
    /// <see langword="null"/> for single-command.
    /// </summary>
    public Func<Exception, QueryContext, InvalidOperationException>? WrapTargetIdTranslationFailure { get; init; }
}

#endif
