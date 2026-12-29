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
#if !EF8
using System.Collections.Concurrent;
#endif
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Query;
using MongoDB.Bson;
using MongoDB.Bson.IO;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using MongoDB.Driver.Linq;
using MongoDB.EntityFrameworkCore.Diagnostics;
using MongoDB.EntityFrameworkCore.Infrastructure;
using MongoDB.EntityFrameworkCore.Query.Expressions;
using MongoDB.EntityFrameworkCore.Query.NativeTranslation;
using MongoDB.EntityFrameworkCore.Query.Visitors.Dependencies;
using MongoDB.EntityFrameworkCore.Serializers;
using MongoDB.EntityFrameworkCore.Storage;

namespace MongoDB.EntityFrameworkCore.Query.Visitors;

/// <summary>
/// A query's native-execution disposition at the compile-time gate. A superset of
/// <see cref="Expressions.NativeRoute"/> that also accounts for a lifted-out vector search and the GroupBy+Join
/// wrong-data decline. Streaming-vs-DOM (<c>AllPendingLookupsAreStreamable</c>) is a separate axis.
/// </summary>
internal enum NativeDisposition
{
    /// <summary>Build a native pipeline.</summary>
    Native,

    /// <summary>Fall back to driver-LINQ; throw only under <see cref="MongoQueryProvider.NativeOnly"/>.</summary>
    Fallback,

    /// <summary>Throw under both <see cref="MongoQueryProvider.Native"/> and <see cref="MongoQueryProvider.NativeOnly"/>: the driver-LINQ fallback returns wrong rows.</summary>
    HardDecline
}

/// <inheritdoc/>
internal sealed class MongoShapedQueryCompilingExpressionVisitor : ShapedQueryCompilingExpressionVisitor
{
    private readonly Type _contextType;
    private readonly bool _threadSafetyChecksEnabled;
    private readonly BsonSerializerFactory _bsonSerializerFactory;

    /// <summary>
    /// Create a <see cref="MongoShapedQueryCompilingExpressionVisitor"/> with the required dependencies and compilation context.
    /// </summary>
    /// <param name="dependencies">The <see cref="ShapedQueryCompilingExpressionVisitorDependencies"/> used by this visitor.</param>
    /// <param name="mongoDependencies">MongoDB-specific dependencies used by this visitor.</param>
    /// <param name="queryCompilationContext">The <see cref="QueryCompilationContext"/> for this specific query.</param>
    public MongoShapedQueryCompilingExpressionVisitor(
        ShapedQueryCompilingExpressionVisitorDependencies dependencies,
        MongoShapedQueryCompilingExpressionVisitorDependencies mongoDependencies,
        QueryCompilationContext queryCompilationContext)
        : base(dependencies, queryCompilationContext)
    {
        _contextType = queryCompilationContext.ContextType;
        _threadSafetyChecksEnabled = dependencies.CoreSingletonOptions.AreThreadSafetyChecksEnabled;
        _bsonSerializerFactory = mongoDependencies.BsonSerializerFactory;
    }

#if !EF8
    /// <inheritdoc/>
    protected override Expression VisitExtension(Expression extensionExpression)
        => extensionExpression is MongoNonQueryExpression nonQueryExpression
            ? VisitNonQuery(nonQueryExpression)
            : base.VisitExtension(extensionExpression);

    private Expression VisitNonQuery(MongoNonQueryExpression nonQueryExpression)
    {
        var entityType = nonQueryExpression.SourceQuery.CollectionExpression.EntityType;

        MongoBulkPlanBuilder.EnsureBulkRootTypeOrThrow(entityType, nonQueryExpression);

        if (nonQueryExpression.Strategy == MongoNonQueryExpression.BulkStrategy.TwoPhase)
        {
            // Two-phase needs the entity's _id key to project phase-1 targets and act by { _id: $in }.
            MongoBulkPlanBuilder.EnsureKeyOrThrow(entityType, nonQueryExpression);
        }

        // The plan closes over compile-time constants and is embedded in the compiled query; its delegates translate at
        // runtime and MongoBulkOperationExecutor (Storage) runs the writes.
        var plan = MongoBulkPlanBuilder.Create(entityType, _bsonSerializerFactory, nonQueryExpression);

        var executor = QueryCompilationContext.IsAsync
            ? MongoBulkExecuteAsyncMethodInfo
            : MongoBulkExecuteMethodInfo;

        return Expression.Call(
            null,
            executor,
            QueryCompilationContext.QueryContextParameter,
            Expression.Constant(plan));
    }

#endif

    /// <inheritdoc/>
    protected override Expression VisitShapedQuery(ShapedQueryExpression shapedQueryExpression)
    {
        if (shapedQueryExpression.QueryExpression is not MongoQueryExpression { Select: { ClientDistinct: true } or { ClientContains: not null } } clientFinished)
        {
            return VisitNativeShapedQuery(shapedQueryExpression);
        }

        // The client finishes the rows of the native query. When the query does not run natively (DriverLinq, or a pipeline that cannot be lowered), the
        // driver runs the whole captured chain, operator included, so there is nothing for the client to finish.
        var select = clientFinished.Select;
        var queryProvider = ((MongoQueryCompilationContext)QueryCompilationContext).QueryProvider;
        if (queryProvider == MongoQueryProvider.DriverLinq || TryBuildNativeFactory(queryProvider, clientFinished) == null)
        {
            select.ClientDistinct = false;
            select.ClientContains = null;
            return VisitNativeShapedQuery(shapedQueryExpression);
        }

        var rows = select.ClientContains is { } terminal
            ? shapedQueryExpression.UpdateShaperExpression(terminal.RowShaper).UpdateResultCardinality(ResultCardinality.Enumerable)
            : shapedQueryExpression;
        var finished = VisitNativeShapedQuery(rows);
        var rowType = finished.Type.GetInterfaces().Concat([finished.Type])
            .First(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>)).GetGenericArguments()[0];

        if (select.ClientDistinct)
        {
            finished = Expression.Call(
                typeof(MongoClientOperators).GetMethod(nameof(MongoClientOperators.Distinct))!.MakeGenericMethod(rowType), finished);
        }

        if (select.ClientContains is { } contains)
        {
            finished = Expression.Call(
                typeof(MongoClientOperators).GetMethod(nameof(MongoClientOperators.Contains))!.MakeGenericMethod(rowType),
                QueryCompilationContext.QueryContextParameter,
                finished,
                BuildRuntimeValue(contains.Item, rowType));
        }

        return finished;
    }

    // `queryContext => value`: a constant, or the query parameter's value read from the context at execution.
    private static Expression BuildRuntimeValue(Expression item, Type valueType)
    {
        var queryContext = QueryCompilationContext.QueryContextParameter;
        Expression body = item switch
        {
            ConstantExpression constant => constant,
#if EF8 || EF9
            ParameterExpression parameter => Expression.Call(
                typeof(MongoClientOperators).GetMethod(nameof(MongoClientOperators.ParameterValue))!.MakeGenericMethod(parameter.Type),
                queryContext,
                Expression.Constant(parameter.Name)),
#else
            QueryParameterExpression parameter => Expression.Call(
                typeof(MongoClientOperators).GetMethod(nameof(MongoClientOperators.ParameterValue))!.MakeGenericMethod(parameter.Type),
                queryContext,
                Expression.Constant(parameter.Name)),
#endif
            _ => throw new InvalidOperationException("Unexpected client Contains item.")
        };

        if (body.Type != valueType)
        {
            body = Expression.Convert(body, valueType);
        }

        // The compiled form closes over nothing: the context is its parameter.
        var contextParameter = Expression.Parameter(typeof(QueryContext), "queryContext");
        body = new ParameterReplacer(queryContext, contextParameter).Visit(body);
        return Expression.Constant(Expression.Lambda(body, contextParameter).Compile(), typeof(Func<,>).MakeGenericType(typeof(QueryContext), valueType));
    }

    private sealed class ParameterReplacer(ParameterExpression search, ParameterExpression replacement) : System.Linq.Expressions.ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node)
            => node == search ? replacement : node;
    }

    private Expression VisitNativeShapedQuery(ShapedQueryExpression shapedQueryExpression)
    {
        if (shapedQueryExpression.QueryExpression is not MongoQueryExpression mongoQueryExpression)
        {
            throw new NotSupportedException($" Unhandled expression node type '{nameof(shapedQueryExpression.QueryExpression)}'");
        }

        // A non-deterministic call (Random.Next, Guid.NewGuid) would be evaluated once and baked into the pipeline: refuse in every mode.
        NonDeterministicCalls.ThrowIfAnyNonDeterministic(mongoQueryExpression.CapturedExpression);

        mongoQueryExpression.Comment = CreateQueryComment(QueryCompilationContext.Tags);

        // HardDecline: the driver-LINQ fallback returns silently wrong data, so throw under Native/NativeOnly (explicit DriverLinq opts in).
        var mode = ((MongoQueryCompilationContext)QueryCompilationContext).QueryProvider;
        if (ClassifyNativeDisposition(mongoQueryExpression, mode) == NativeDisposition.HardDecline)
        {
            // Wrong-data provenances are independent and can co-occur; list every cause that applies.
            var causes = new List<string>();
            if (mongoQueryExpression.Select.IsGroupByFallbackUnsafe)
            {
                causes.Add(
                    "Query combines GroupBy with a Join, which the native translator does not support and whose "
                    + "driver-LINQ fallback returns incorrect results");
            }
            Debug.Assert(causes.Count > 0, "HardDecline implies at least one wrong-data cause is set.");
            throw new NativeTranslationNotSupportedException(
                string.Join(". ", causes) + "; use MongoQueryProvider.DriverLinq to opt in to the driver-LINQ execution of this query.");
        }

        var rootEntityType = mongoQueryExpression.CollectionExpression.EntityType;
        var projectedEntityType = QueryCompilationContext.Model.FindEntityType(
            shapedQueryExpression.ResultCardinality == ResultCardinality.Enumerable
                ? shapedQueryExpression.Type.TryGetItemType()!
                : shapedQueryExpression.Type);

        // Whole-element owned SelectMany: the lowerer emits $unwind + $replaceRoot, so root the shaper at the owned type; each document is one element.
        // Must precede the projectedEntityType == null fallback: FindEntityType returns null for a shared-type owned element, but
        // InnerEntityType (from the navigation) is correct.
        if (mongoQueryExpression.Select.UnwindSource is { WholeElement: true } wholeElementUnwind)
        {
            var elementType = wholeElementUnwind.InnerEntityType;
            return CompileShapedQuery(shapedQueryExpression, mongoQueryExpression, elementType,
                CreateDomBindingRemover(elementType, mongoQueryExpression));
        }

        // An entity the query constructs itself (`Select(o => new Order { Code = o.Code + "!" })`) has the entity's CLR type but is a projection:
        // it is bound and read as one, not materialized from the document.
        if (projectedEntityType == null
            || (mongoQueryExpression.Select.Route == NativeRoute.Projection
                && shapedQueryExpression.ShaperExpression is MemberInitExpression or NewExpression))
        {
            return VisitProjectedQuery(shapedQueryExpression, rootEntityType, mongoQueryExpression);
        }

        // Entity path. A bare join INNER leaf (Select(ti => ti.Inner)) is read from the whole document's _lookup_<Nav> field, which only the
        // native pipeline returns (the driver pushes the Select down as `_v`), so strip that Select on fallback.
        return CompileShapedQuery(shapedQueryExpression, mongoQueryExpression, rootEntityType,
            CreateDomBindingRemover(rootEntityType, mongoQueryExpression),
            allowProjectionStreaming: true,
            allowWrappedEntityStreaming: true,
            stripBareProjectionOnFallback: mongoQueryExpression.Select.HasBareJoinInnerEntityLeaf);
    }

    private MethodCallExpression VisitProjectedQuery(
        ShapedQueryExpression shapedQueryExpression,
        IEntityType rootEntityType,
        MongoQueryExpression mongoQueryExpression)
    {
        var queryProvider = ((MongoQueryCompilationContext)QueryCompilationContext).QueryProvider;

        // A grouping with no bound aggregate projection still carries the placeholder GroupByShaperExpression, which VerifyNoClientConstant
        // would reject: surface the coverage decision first (NativeOnly throws the native exception; other modes get the driver's error).
        if (mongoQueryExpression.Select.Route == NativeRoute.Fallback
            && shapedQueryExpression.ShaperExpression is GroupByShaperExpression)
        {
            ThrowIfNativeOnlyForbidsFallback(queryProvider, "Query groups without a supported aggregate projection");
            ThrowIfDriverLinqCaseMapsGroupedResult(mongoQueryExpression.CapturedExpression);
        }

        VerifyNoClientConstant(shapedQueryExpression.ShaperExpression);

        // The native GroupBy, projection and scalar-aggregate branches below sit before the NativeOnly guard so representable shapes succeed natively.
        if (queryProvider != MongoQueryProvider.DriverLinq
            && mongoQueryExpression.Select.Route == NativeRoute.GroupBy)
        {
            // A grouping's result documents are flat (`_id` parts and accumulators under their aliases), so a shaper that reads them only
            // through simple scalar reads streams like a scalar projection; any other read keeps the DOM shaper.
            return CompileShapedQuery(shapedQueryExpression, mongoQueryExpression, rootEntityType,
                CreateDomBindingRemover(rootEntityType, mongoQueryExpression),
                allowStreaming: false,
                allowProjectionStreaming: true);
        }

        if (queryProvider != MongoQueryProvider.DriverLinq
            && mongoQueryExpression.Select.Route == NativeRoute.Projection)
        {
            // Read the strip tier here, on the only branch that builds the alias-addressed projection shaper, so
            // it stays disjoint from the mixed path's StripPushedDownSelect below (never stripped twice).
            return CompileShapedQuery(shapedQueryExpression, mongoQueryExpression, rootEntityType,
                CreateDomBindingRemover(rootEntityType, mongoQueryExpression),
                allowStreaming: false,
                allowProjectionStreaming: true,
                stripBareProjectionOnFallback: ShouldStripBareProjectionOnFallback(mongoQueryExpression.Select),
                createFallbackBindingRemover: HasJoinScopeInnerEntityProjectionLeaf(mongoQueryExpression)
                                              || HasDocumentConstructionProjectionLeaf(mongoQueryExpression)
                                              // Its shaper reads the ternary's test and branch reads by aliases the
                                              // driver's push-down of the same Select doesn't produce; the mixed
                                              // reader evaluates both off whole documents.
                                              || mongoQueryExpression.Select.HasClientConditionalProjectionLeaf
                    ? (bsonDoc, behavior) => new MongoMixedProjectionBindingRemovingExpressionVisitor(
                        rootEntityType, mongoQueryExpression, bsonDoc, behavior)
                    : null);
        }

        // Native scalar aggregate. The predicate may still hold a shape the lowerer can't emit (e.g. parameterized string.Contains), so lowering can fall back.
        if (queryProvider != MongoQueryProvider.DriverLinq
            && mongoQueryExpression.Select.Route == NativeRoute.ScalarAggregate)
        {
            var aggregateFactory = TryBuildPipeline(mongoQueryExpression, queryProvider);
            if (aggregateFactory != null)
            {
                var cardinality = mongoQueryExpression.Select.Cardinality!;

                // Min/Max return a stored value, so a bare-property operand reads back through that property's serializer (enum, DateOnly, char,
                // Local-kind DateTime); a Local-kind DateTime reached through a ternary/coalesce reads back with that kind too.
                var minMaxOperand =
                    cardinality is { Aggregate: MongoAggregateOperator.Min or MongoAggregateOperator.Max, Selector: { } operand }
                        ? operand
                        : null;
                var readProperty = minMaxOperand == null
                    ? null
                    : NativeAggregateReadBack.FindOperandProperty(mongoQueryExpression.Select, minMaxOperand);
                var dateTimeKindSource = readProperty == null && minMaxOperand != null
                    ? NativeDateTimeKindReadBack.FindForAggregateOperand(mongoQueryExpression.Select, minMaxOperand)
                    : null;
                var scalarSerializer = readProperty != null
                    ? BsonSerializerFactory.CreateTypeSerializer(readProperty)
                    : dateTimeKindSource != null
                        ? BsonSerializerFactory.CreateTypeSerializer(cardinality.ResultType, dateTimeKindSource)
                        : null;
                return Expression.Call(null,
                    ExecuteAggregateMethodInfo.MakeGenericMethod(rootEntityType.ClrType, cardinality.ResultType),
                    QueryCompilationContext.QueryContextParameter,
                    Expression.Constant(rootEntityType),
                    Expression.Constant(_bsonSerializerFactory),
                    Expression.Constant(mongoQueryExpression),
                    Expression.Constant(_contextType),
                    Expression.Constant(_threadSafetyChecksEnabled),
                    Expression.Constant(cardinality),
                    Expression.Constant(aggregateFactory),
                    Expression.Constant(
                        scalarSerializer,
                    typeof(IBsonSerializer)));
            }

            // Fell back (Native only): the predicate/selector couldn't be lowered; continue to the driver-LINQ aggregate path.
        }

        // Native whole-entity ctor-wrap (`x => new SomeDto(x)`): stays on NativeRoute.WholeEntity with no $project; DOM only.
        // WholeEntity is Route's fallthrough answer, not an affirmative binding, so the shape is also checked (IsCtorWrappedEntityShaper).
        if (queryProvider != MongoQueryProvider.DriverLinq
            && mongoQueryExpression.Select.Route == NativeRoute.WholeEntity
            && IsCtorWrappedEntityShaper(
                shapedQueryExpression.ShaperExpression, mongoQueryExpression.Select.HasClientWrappedWholeEntityShaper))
        {
            return CompileShapedQuery(shapedQueryExpression, mongoQueryExpression, rootEntityType,
                CreateDomBindingRemover(rootEntityType, mongoQueryExpression),
                allowStreaming: false,
                allowProjectionStreaming: true,
                allowWrappedEntityStreaming: true);
        }

        // Any other projected query runs through driver-LINQ push-down or the mixed client-side shaper, so it is
        // a coverage failure under NativeOnly.
        ThrowIfNativeOnlyForbidsFallback(queryProvider, "Query projects a non-entity result");
        ThrowIfDriverLinqCaseMapsGroupedResult(mongoQueryExpression.CapturedExpression);

        // HasStringSequenceProjectionLeaf restores what ProjectionAnalyzer.CanPushDown can no longer see: the native string-sequence leaf
        // erases the Enumerable.* call from the shaper, and without this the driver throws ("unable to determine which serializer to use").
        // The mixed shaper re-applies the operator. A projected ToLower/ToUpper (driver's are ASCII-only) also takes the mixed shaper, but only
        // when the Select can be stripped (not with a Distinct after it). An index-based positional-ctor shaper stays on push-down: its
        // synthetic `_ctorArg<N>` aliases aren't in a whole document.
        if (!mongoQueryExpression.Select.HasStringSequenceProjectionLeaf
            && ProjectionAnalyzer.CanPushDown(shapedQueryExpression.ShaperExpression)
            && !(ProjectionAnalyzer.HasCaseMappingProjectedValue(shapedQueryExpression.ShaperExpression)
                 && !mongoQueryExpression.Select.HasPositionalCtorProjectionShaper
                 && !ReferenceEquals(
                     StripPushedDownSelect(mongoQueryExpression.CapturedExpression), mongoQueryExpression.CapturedExpression)))
        {
            return Expression.Call(null,
                ExecuteProjectedQueryMethodInfo.MakeGenericMethod(rootEntityType.ClrType,
                    shapedQueryExpression.ShaperExpression.Type),
                QueryCompilationContext.QueryContextParameter,
                Expression.Constant(rootEntityType),
                Expression.Constant(_bsonSerializerFactory),
                Expression.Constant(mongoQueryExpression),
                Expression.Constant(_contextType),
                Expression.Constant(_threadSafetyChecksEnabled),
                Expression.Constant(shapedQueryExpression.ResultCardinality));
        }

        // Mixed path: projection contains entity references LINQ V3 can't handle. Strip the Select so the driver returns whole documents and
        // the client-side shaper projects. The Select may be outermost or under a no-arg cardinality terminator, which is rebound to the
        // un-projected source type. An operator composed over the Select (Distinct, set op) survives the strip and yields projected documents
        // lacking an owned-reference leaf's owner key; detected by the remaining chain no longer yielding entity documents.
        mongoQueryExpression.CapturedExpression = StripPushedDownSelect(mongoQueryExpression.CapturedExpression);
        var pushedDownSelectRetained = mongoQueryExpression.CapturedExpression is { } strippedCaptured
                                       && rootEntityType.Model.FindEntityType(
                                           GetQueryableElementType(strippedCaptured.Type)) == null;

        return CompileShapedQuery(shapedQueryExpression, mongoQueryExpression, rootEntityType,
            (bsonDoc, behavior) => new MongoMixedProjectionBindingRemovingExpressionVisitor(
                rootEntityType, mongoQueryExpression, bsonDoc, behavior, pushedDownSelectRetained));
    }

    /// <summary>
    /// True when <paramref name="shaperExpression"/> is a whole-entity wrap: a ctor-only DTO
    /// <see cref="NewExpression"/> (<c>Members == null</c>) over the entity shaper, an opaque client
    /// <see cref="MethodCallExpression"/> with exactly one operand being the entity shaper (possibly wrapped in
    /// <see cref="IncludeExpression"/>s), or a client-only body/construction around those. Narrows the
    /// <see cref="NativeRoute.WholeEntity"/> fallthrough route in <see cref="VisitProjectedQuery"/>.
    /// </summary>
    /// <remarks>
    /// The method-call and general arms share the emit side's shape rule (<see cref="NativeClientWholeEntityShape"/>). The general arm needs
    /// HasClientWrappedWholeEntityShaper so a plain translatable tree keeps falling through to push-down
    /// (Ternary_Null_Equals_Non_Numeric_First_Part).
    /// </remarks>
    private static bool IsCtorWrappedEntityShaper(Expression shaperExpression, bool hasClientWrappedWholeEntityShaper)
        => shaperExpression switch
        {
            NewExpression { Members: null, Arguments: [var ctorArgument] } => IsEntityShaperOperand(ctorArgument),
            MethodCallExpression methodCall => NativeClientWholeEntityShape.HasSoleWholeEntityOperand(
                methodCall, ClassifyClientWholeEntityShaperOperand),
            ConditionalExpression or BinaryExpression or UnaryExpression or MemberExpression
                or NewArrayExpression or ListInitExpression or MemberInitExpression or NewExpression
                when hasClientWrappedWholeEntityShaper =>
                NativeClientWholeEntityShape.IsClientOnlyTree(shaperExpression, ClassifyClientWholeEntityShaperOperand),
            _ => false
        };

    /// <summary>
    /// The read-side classifier for <see cref="NativeClientWholeEntityShape"/>: over the bound shaper the selector
    /// parameter has become the entity shaper. A <see cref="ProjectionBindingExpression"/> reads the row, so it
    /// classifies as <see cref="ClientWholeEntityOperand.Walk"/> and the walk declines it: resolved by its projection
    /// member off the whole raw document (no $project narrowed it), it would read null.
    /// </summary>
    internal static ClientWholeEntityOperand ClassifyClientWholeEntityShaperOperand(Expression node)
        => IsEntityShaperOperand(node)
            ? ClientWholeEntityOperand.WholeEntity
            : RowReadFinder.ReadsRow(node)
                ? ClientWholeEntityOperand.Walk
                : ClientWholeEntityOperand.EntityFree;

    private static bool IsEntityShaperOperand(Expression operand)
        => operand.UnwrapIncludes() is StructuralTypeShaperExpression;

    // Finds anything in a shaper subtree that reads the row: an entity shaper, a projection binding, or any other
    // extension node (conservatively, since it can't be proven row-free).
    private sealed class RowReadFinder : System.Linq.Expressions.ExpressionVisitor
    {
        private bool _found;

        internal static bool ReadsRow(Expression node)
        {
            var finder = new RowReadFinder();
            finder.Visit(node);
            return finder._found;
        }

        public override Expression? Visit(Expression? node)
        {
            if (_found || node == null)
            {
                return node;
            }

            if (node.NodeType == ExpressionType.Extension)
            {
                _found = true;
                return node;
            }

            return base.Visit(node);
        }
    }

    /// <summary>
    /// Remove the projection <c>Select</c> from the captured query chain so the shaper runs client-side
    /// over full <see cref="BsonDocument"/>s. The Select may be the outermost node, or wrapped by a single
    /// no-arg cardinality terminator (e.g. <c>First</c>, <c>Single</c>) emitted by EF Core for cardinality
    /// reducers such as <c>AssertFirst</c>. The terminal operator is preserved with its generic argument
    /// retargeted to the Select's source element type.
    /// </summary>
    private static Expression? StripPushedDownSelect(Expression? captured)
    {
        if (captured is not MethodCallExpression call || call.Method.DeclaringType != typeof(Queryable))
        {
            return captured;
        }

        if (call.Method.Name == nameof(Queryable.Select) && call.Arguments.Count == 2)
        {
            return call.Arguments[0];
        }

        if (call.Method.IsGenericMethod
            && call.Method.GetParameters().Length == 1
            && call.Method.Name is nameof(Queryable.Single) or nameof(Queryable.SingleOrDefault)
                or nameof(Queryable.First) or nameof(Queryable.FirstOrDefault)
                or nameof(Queryable.Last) or nameof(Queryable.LastOrDefault)
            && call.Arguments is [MethodCallExpression { Method: { Name: nameof(Queryable.Select), DeclaringType: var st } } innerSelect]
            && st == typeof(Queryable))
        {
            var newSource = innerSelect.Arguments[0];
            var newSourceType = newSource.Type.GetGenericArguments()[0];
            var rebound = call.Method.GetGenericMethodDefinition().MakeGenericMethod(newSourceType);
            return Expression.Call(rebound, newSource);
        }

        return captured;
    }

    // The element type of an IQueryable<T> chain, or the type itself for a cardinality terminal (First, Single, ...).
    private static Type GetQueryableElementType(Type type)
        => type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IQueryable<>)
            ? type.GetGenericArguments()[0]
            : type.GetInterfaces()
                  .FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IQueryable<>))
                  ?.GetGenericArguments()[0]
              ?? type;

    /// <summary>
    /// Throws when the captured chain, about to run on driver-LINQ, is a grouped query holding a case mapping
    /// (<c>ToUpper</c>/<c>ToLower</c>, incl. Invariant) in the <c>GroupBy</c>'s key/element/result selector, in an
    /// operator composed after it, or in any lambda of an ungrouped source it groups or combines with (either side of a
    /// set op or join). The driver would compute it with <c>$toUpper</c>/<c>$toLower</c>, which are ASCII-only and map
    /// null to <c>""</c>, so the answer would be silently wrong.
    /// </summary>
    /// <remarks>Only reached when the query doesn't run natively; the native <c>$group</c> re-applies the call client-side.</remarks>
    private static void ThrowIfDriverLinqCaseMapsGroupedResult(Expression? captured)
    {
        if (Scan(captured).CaseMapped)
        {
            throw new InvalidOperationException(
                "A grouped query uses ToUpper/ToLower (or ToUpperInvariant/ToLowerInvariant), which this query could only "
                + "evaluate on the server with $toUpper/$toLower. Those are ASCII-only and map null to an empty string, so "
                + "the results would not match .NET. Apply the case mapping after the query (e.g. after AsEnumerable()), "
                + "or use a GroupBy projection the native query translator supports.");
        }

        static (bool Grouped, bool CaseMapped) Scan(Expression? expression)
        {
            if (expression is not MethodCallExpression call)
            {
                return (false, false);
            }

            var grouped = false;
            var caseMapped = false;
            var sources = new List<(Expression Argument, bool Grouped)>();
            foreach (var argument in call.Arguments)
            {
                var (sourceGrouped, sourceCaseMapped) = Scan(argument);
                grouped |= sourceGrouped;
                caseMapped |= sourceCaseMapped;
                sources.Add((argument, sourceGrouped));
            }

            grouped |= call.Method.DeclaringType == typeof(Queryable) && call.Method.Name == nameof(Queryable.GroupBy);

            caseMapped |= grouped
                          && (HasCaseMappingLambda(call)
                              || sources.Any(source => !source.Grouped && HasCaseMappingInSource(source.Argument)));

            return (grouped, caseMapped);
        }

        static bool HasCaseMappingLambda(MethodCallExpression call)
            => call.Arguments.Select(a => a.UnwrapQuote()).OfType<LambdaExpression>()
                .Any(l => NativeCaseMapping.ContainsCaseMappingCall(l.Body));

        // A case mapping in any lambda anywhere in an ungrouped source, through every source argument (both sides of a set op or join).
        static bool HasCaseMappingInSource(Expression source)
            => source is MethodCallExpression sourceCall
               && (HasCaseMappingLambda(sourceCall) || sourceCall.Arguments.Any(HasCaseMappingInSource));
    }

    /// <summary>
    /// Whether a native-factory decline on the <see cref="NativeRoute.Projection"/> route must strip the
    /// pushed-down <c>Select</c> from the captured chain before handing it to the driver-LINQ bridge.
    /// </summary>
    /// <remarks>
    /// The shaper is built before native-vs-driver is decided, so a late decline hands the alias-addressed DOM shaper the driver's own
    /// <c>$project</c>. That breaks when the emit side registered an alias override (a bare selector the driver names <c>_v</c>, or an
    /// <c>OwnsOne</c>-hop array leaf, which silently yields empty collections); stripping yields whole documents, which a
    /// <see cref="ProjectionAliasTier.DocumentPath"/> alias reads correctly. <see cref="ProjectionAliasTier.Synthetic"/> must not strip:
    /// its <c>_v</c> alias relies on the driver's push-down ("Document element '_v' is missing but required"). Read the tier as data,
    /// never by sniffing the alias. <c>internal</c> for unit tests.
    /// </remarks>
    internal static bool ShouldStripBareProjectionOnFallback(MongoSelectDefinition select)
        => select.HasDocumentPathAliasOverride;

    /// <summary>
    /// Whether the <see cref="NativeRoute.Projection"/> route staged a whole-entity join inner leaf, whose alias
    /// (the <c>$lookup</c> prefix, e.g. <c>_lookup_Orders</c>) the driver-LINQ bridge never renders.
    /// </summary>
    /// <remarks>
    /// On a late <c>TryBuildNativeFactory</c> decline the bridge renders <c>{"o": "$$ROOT", "r": "$_lookup_Orders"}</c>, so the inner entity would
    /// come back silently null. Stripping the <c>Select</c> and shaping with <see cref="MongoMixedProjectionBindingRemovingExpressionVisitor"/>
    /// matches explicit DriverLinq. Not applied to other Projection fallbacks (member-name leaves read correctly; computed leaves would break).
    /// The <see cref="MongoElementRefExpression"/> check avoids relying on <c>NativeJoinScopeProjectionBinder</c>'s alias-collision invariant.
    /// </remarks>
    private static bool HasJoinScopeInnerEntityProjectionLeaf(MongoQueryExpression mongoQueryExpression)
        => mongoQueryExpression.Select.JoinScope is { } scope
           && mongoQueryExpression.Select.Projection.Any(
               p => p.Alias == scope.Levels[0].InnerPrefix && p.Expression is MongoElementRefExpression);

    /// <summary>
    /// Like <see cref="HasJoinScopeInnerEntityProjectionLeaf"/>, for a constructed sub-entity leaf
    /// (<c>new { Copy = new Book { Id = b.Id } }</c>): its members exist only nested under the native
    /// <c>$project</c> alias, so a late decline must strip the <c>Select</c> and use the mixed removing visitor,
    /// whose <c>ReadDocumentConstructionMember</c> reads each member at its natural path.
    /// </summary>
    private static bool HasDocumentConstructionProjectionLeaf(MongoQueryExpression mongoQueryExpression)
        => mongoQueryExpression.Select.Projection.Any(p => p.Expression is MongoDocumentConstructionExpression);

    private static Func<ParameterExpression, QueryTrackingBehavior, System.Linq.Expressions.ExpressionVisitor>
        CreateDomBindingRemover(IEntityType entityType, MongoQueryExpression mongoQueryExpression)
        => (bsonDoc, behavior) => new MongoProjectionBindingRemovingExpressionVisitor(
            entityType, mongoQueryExpression, bsonDoc, behavior);

    private MethodCallExpression CompileShapedQuery(
        ShapedQueryExpression shapedQueryExpression,
        MongoQueryExpression mongoQueryExpression,
        IEntityType rootEntityType,
        Func<ParameterExpression, QueryTrackingBehavior, System.Linq.Expressions.ExpressionVisitor> createBindingRemover,
        bool allowStreaming = true,
        bool allowProjectionStreaming = false,
        bool allowWrappedEntityStreaming = false,
        bool stripBareProjectionOnFallback = false,
        Func<ParameterExpression, QueryTrackingBehavior, System.Linq.Expressions.ExpressionVisitor>?
            createFallbackBindingRemover = null)
    {
        _shaperIncludes = IncludedNavigationFinder.Find(shapedQueryExpression.ShaperExpression);

        // An Include of a keyless entity has no key to join on: the DOM path reports it.
        if (rootEntityType.FindPrimaryKey() == null && _shaperIncludes.Count > 0)
        {
            allowStreaming = false;
            allowProjectionStreaming = false;
            allowWrappedEntityStreaming = false;
        }

        var bsonDocParameter = Expression.Parameter(typeof(BsonDocument), "bsonDoc");
        var trackingBehavior = QueryCompilationContext.QueryTrackingBehavior;
        var mode = ((MongoQueryCompilationContext)QueryCompilationContext).QueryProvider;

        // The gate is decided once at compile time; per execution the factory is only re-bound (factory.Build), so exactly one shaper is compiled.
        var nativeFactory = TryBuildNativeFactory(mode, mongoQueryExpression);
        if (nativeFactory == null)
        {
            ThrowIfDriverLinqCaseMapsGroupedResult(mongoQueryExpression.CapturedExpression);
        }

        // Late-fallback strip: the driver renders the pushed-down Select with its own aliases, which disagree with the alias-addressed shaper
        // above (see ShouldStripBareProjectionOnFallback, HasJoinScopeInnerEntityProjectionLeaf). Arms are disjoint; one branch so it never runs twice.
        var useFallbackBindingRemover = nativeFactory == null && createFallbackBindingRemover != null;
        if (nativeFactory == null && (stripBareProjectionOnFallback || useFallbackBindingRemover))
        {
            mongoQueryExpression.CapturedExpression =
                StripPushedDownSelect(mongoQueryExpression.CapturedExpression);
        }

        var streaming = allowStreaming
            && nativeFactory != null
            && StreamingEligibility.IsEligible(rootEntityType, GetStreamingLookupCollections(mongoQueryExpression))
            // A bare join-INNER entity leaf (`Clients.Select(c => c.Company)`) materializes the joined entity, not the root, so
            // the root-typed streaming rewriter has no locals for it: DOM shaper.
            && !mongoQueryExpression.Select.HasBareJoinInnerEntityLeaf
            && AllPendingLookupsAreStreamable(mongoQueryExpression);

        var shaperBody = shapedQueryExpression.ShaperExpression;
        var bsonInjector = new BsonDocumentInjectingExpressionVisitor();
        shaperBody = bsonInjector.Visit(shaperBody);
#if EF8 || EF9
        var injectedBody = InjectEntityMaterializers(shaperBody);
#else
        var injectedBody = InjectStructuralTypeMaterializers(shaperBody);
#endif

        var standAloneStateManager = QueryCompilationContext.QueryTrackingBehavior ==
                                     QueryTrackingBehavior.NoTrackingWithIdentityResolution;

        if (streaming)
        {
            // One-pass "deserialize IS materialize": the compiled shaper reads one document off the cursor's IBsonReader and becomes the
            // output serializer's Deserialize body, so the cursor yields TEntity directly. Un-streamable shapes fall back to DOM (except NativeOnly).
            var readerParameter = Expression.Parameter(typeof(IBsonReader), "__reader");
            var contextParameter = Expression.Parameter(typeof(BsonDeserializationContext), "__context");
            try
            {
                var trackedQuery = trackingBehavior is QueryTrackingBehavior.TrackAll
                    or QueryTrackingBehavior.NoTrackingWithIdentityResolution;
                // A reference a document must have (a required navigation to a collection the lookup matches by `_id`): the reader drops a row
                // whose lookup found nothing, so the pipeline need not filter on the server (see MongoUnwindStage.ClientFiltered).
                // A ThenInclude reads its parent's lookup, which the cursor must then see unwound by the server: it filters nothing itself.
                var thenIncludeReferences = GetStreamingThenIncludeReferences(mongoQueryExpression);
                var requiredReferences = thenIncludeReferences.Count > 0
                    ? []
                    : mongoQueryExpression.GetStreamingReferenceLookups()
                        .Where(lookup => lookup.CanBeFilteredOnClient)
                        .Select(lookup => lookup.Navigation!)
                        .ToList();
                var rewriter = new MongoStreamingEntityMaterializerRewriter(
                    rootEntityType, trackedQuery, GetStreamingLookupCollections(mongoQueryExpression), requiredReferences,
                    thenIncludeReferences, GetStreamingCollectionAliases(mongoQueryExpression), GetStreamingNestedAliases(mongoQueryExpression));
                var onePassBody = rewriter.Rewrite(injectedBody, readerParameter, contextParameter);

                var onePassLambda = Expression.Lambda(
                    onePassBody,
                    QueryCompilationContext.QueryContextParameter,
                    readerParameter,
                    contextParameter);
                var compiledOnePassShaper = onePassLambda.Compile(); // Func<QueryContext, IBsonReader, BsonDeserializationContext, TResult>

                // An untracked query's cursor yields the finished TResult, so the QueryingEnumerable shaper is identity. A tracked
                // query's yields MongoMaterializedRow<TResult>: the entity as constructed, plus the tracking left to do when the
                // enumerator reaches it, which the serializer's static RowShaper does. The output serializer is built per execution
                // (see ExecuteShapedQuery).
                var resultType = onePassLambda.ReturnType;
                Type rowType;
                object rowShaper;
                if (trackedQuery)
                {
                    rowType = typeof(MongoMaterializedRow<>).MakeGenericType(resultType);
                    rowShaper = typeof(MongoEntityMaterializerSerializer<>).MakeGenericType(resultType)
                        .GetField(nameof(MongoEntityMaterializerSerializer<object>.RowShaper))!.GetValue(null)!;
                }
                else
                {
                    rowType = resultType;
                    var rowParameter = Expression.Parameter(resultType, "row");
                    rowShaper = Expression.Lambda(
                        rowParameter, QueryCompilationContext.QueryContextParameter, rowParameter).Compile();
                }

                // The shaper returns no entity for a row it dropped, which the enumerator must skip. The pipeline stops filtering on the server
                // only when the shaper checks every required reference; otherwise it keeps its `$match`.
                Expression? isDropped = null;
                if (rewriter.RowDroppingReferences.Count > 0 && !resultType.IsValueType)
                {
                    var row = Expression.Parameter(rowType, "row");
                    isDropped = Expression.Constant(
                        Expression.Lambda(
                            Expression.Equal(
                                trackedQuery
                                    ? Expression.Property(row, nameof(MongoMaterializedRow<object>.Instance))
                                    : row,
                                Expression.Constant(null, resultType)),
                            row).Compile(),
                        typeof(Func<,>).MakeGenericType(rowType, typeof(bool)));

                    if (rewriter.RowDroppingReferences.Count == requiredReferences.Count)
                    {
                        mongoQueryExpression.FiltersReferenceLookupsOnClient = true;
                        if (TryBuildNativeFactory(mode, mongoQueryExpression) is { } clientFilteredFactory)
                        {
                            nativeFactory = clientFilteredFactory;
                        }
                        else
                        {
                            mongoQueryExpression.FiltersReferenceLookupsOnClient = false;
                        }
                    }
                }

                return BuildExecuteCall(
                    rowType,
                    Expression.Constant(rowShaper),
                    resultType,
                    streaming: true,
                    onePassShaper: Expression.Constant(
                        compiledOnePassShaper,
                        typeof(Func<,,,>).MakeGenericType(
                            typeof(QueryContext), typeof(IBsonReader), typeof(BsonDeserializationContext), resultType)),
                    isDropped: isDropped);
            }
            catch (NativeTranslationNotSupportedException)
            {
                // Entity shape isn't streamable; use DOM (still native, so this holds under NativeOnly too). Only the rewriter's intended signal is
                // caught; any other exception surfaces.
                streaming = false;
            }
        }

        // A whole entity wrapped in client code (`x => new Dto(x)`) is read by the cursor as a whole entity; the wrapper runs per row at MoveNext.
        if (allowWrappedEntityStreaming
            && nativeFactory != null
            && !useFallbackBindingRemover
            && TryBuildWrappedEntityPlan(mongoQueryExpression, rootEntityType, injectedBody, trackingBehavior)
                is { } wrappedPlan)
        {
            return BuildProjectedRowsCall(wrappedPlan);
        }

        // A root-level owned collection of an untracked projection (`new { o.Code, o.Lines }`) is read by the cursor straight into a list of
        // its elements; the rest of the shaper is planned as any projection. If any part cannot be streamed, the DOM shaper below is used.
        if (allowProjectionStreaming
            && nativeFactory != null
            && !useFallbackBindingRemover
            && StreamedCollectionSubstituter.TryRewrite(
                    injectedBody, rootEntityType, mongoQueryExpression, trackingBehavior != QueryTrackingBehavior.NoTracking,
                    out var removedVariables,
                    out var narrowedArrays)
                is { } streamedBody
            && !bsonInjector.AllVariables.Except(removedVariables).Any()
            && MongoProjectionStreamingPlanner.TryPlan(
                    createBindingRemover(bsonDocParameter, trackingBehavior).Visit(streamedBody),
                    bsonDocParameter,
                    QueryCompilationContext.QueryContextParameter,
                    trackingBehavior != QueryTrackingBehavior.NoTracking,
                    nativeFactory.SingleOutputField)
                is { } streamedCollectionProjection)
        {
            // The shaper reads only the element fields its fused Selects need, so the pipeline may ship just those. The factory is rebuilt over the
            // narrowed projection; if that cannot be done the query keeps the wider pipeline (the shaper reads it as well).
            var narrowed = narrowedArrays
                .Select(array => (array.Alias, Replaced: mongoQueryExpression.Select.TryNarrowArrayProjection(array.Alias, array.ElementNames)))
                .Where(array => array.Replaced.HasValue)
                .ToList();
            if (narrowed.Count > 0)
            {
                var narrowedFactory = TryBuildNativeFactory(mode, mongoQueryExpression);
                if (narrowedFactory != null)
                {
                    nativeFactory = narrowedFactory;
                }
                else
                {
                    foreach (var array in narrowed)
                    {
                        mongoQueryExpression.Select.RestoreProjection(array.Replaced!.Value);
                    }
                }
            }

            return BuildProjectedRowsCall(streamedCollectionProjection);
        }

        var domShaperBody = (useFallbackBindingRemover ? createFallbackBindingRemover! : createBindingRemover)(
            bsonDocParameter, trackingBehavior).Visit(injectedBody);

        // Lift all BsonDocument/BsonArray variables to the lambda level so they are
        // accessible across entity boundaries in join projections.
        if (bsonInjector.AllVariables.Count > 0)
        {
            domShaperBody = Expression.Block(
                domShaperBody.Type,
                bsonInjector.AllVariables,
                domShaperBody);
        }

        // A scalar projection whose shaper reads the document only through simple scalar reads is read straight off the cursor into typed
        // slots instead of a BsonDocument per row; the same shaper runs per row over the slots. Anything else keeps the DOM shaper.
        if (allowProjectionStreaming
            && nativeFactory != null
            && !useFallbackBindingRemover
            && bsonInjector.AllVariables.Count == 0
            && MongoProjectionStreamingPlanner.TryPlan(
                    domShaperBody, bsonDocParameter, QueryCompilationContext.QueryContextParameter,
                    singleOutputField: nativeFactory.SingleOutputField)
                is { } streamingProjection)
        {
            return BuildProjectedRowsCall(streamingProjection);
        }

        var shaperLambda = Expression.Lambda(
            domShaperBody,
            QueryCompilationContext.QueryContextParameter,
            bsonDocParameter);
        var compiledShaper = shaperLambda.Compile();

        var projectedType = shaperLambda.ReturnType;

        return BuildExecuteCall(
            typeof(BsonDocument),
            Expression.Constant(compiledShaper),
            projectedType,
            streaming: false);

        MethodCallExpression BuildProjectedRowsCall(MongoProjectionStreamingPlanner.Plan plan)
            => Expression.Call(null,
                ExecuteProjectedRowsMethodInfo.MakeGenericMethod(plan.RowType, rootEntityType.ClrType, plan.ResultType),
                QueryCompilationContext.QueryContextParameter,
                Expression.Constant(rootEntityType),
                Expression.Constant(_bsonSerializerFactory),
                Expression.Constant(mongoQueryExpression),
                Expression.Constant(plan.Shaper),
                Expression.Constant(_contextType),
                Expression.Constant(_threadSafetyChecksEnabled),
                Expression.Constant(shapedQueryExpression.ResultCardinality),
                Expression.Constant(nativeFactory, typeof(MongoPipelineFactory)),
                Expression.Constant(plan.RowReader),
                Expression.Constant(plan.TracksEntities),
                Expression.Constant(plan.TracksEntities && standAloneStateManager));

        MethodCallExpression BuildExecuteCall(
            Type rowType, Expression compiledShaper, Type returnType, bool streaming, Expression? onePassShaper = null,
            Expression? isDropped = null)
            => Expression.Call(null,
                ExecuteShapedQueryMethodInfo.MakeGenericMethod(
                    rowType, rootEntityType.ClrType, returnType),
                QueryCompilationContext.QueryContextParameter,
                Expression.Constant(rootEntityType),
                Expression.Constant(_bsonSerializerFactory),
                Expression.Constant(mongoQueryExpression),
                compiledShaper,
                Expression.Constant(_contextType),
                Expression.Constant(standAloneStateManager),
                Expression.Constant(_threadSafetyChecksEnabled),
                Expression.Constant(shapedQueryExpression.ResultCardinality),
                Expression.Constant(nativeFactory, typeof(MongoPipelineFactory)),
                Expression.Constant(streaming),
                onePassShaper ?? Expression.Constant(
                    null,
                    typeof(Func<,,,>).MakeGenericType(
                        typeof(QueryContext), typeof(IBsonReader), typeof(BsonDeserializationContext), returnType)),
                isDropped ?? Expression.Constant(null, typeof(Func<,>).MakeGenericType(rowType, typeof(bool))));
    }

    // Whether two entity shapers of one type read the same document: a joined entity of the root's own type (a self-reference such as
    // `e.Manager`) is another entity, not another use of this one. The document each reads is what its shaper assigns to its document variable.
    private static bool ReadsSameDocument(Expression shaper, Expression other)
    {
        static Expression? DocumentSource(Expression shaper)
        {
            while (shaper is IncludeExpression include)
            {
                shaper = include.EntityExpression;
            }

            return shaper is BlockExpression { Expressions: [BinaryExpression { NodeType: ExpressionType.Assign } assign, ..] } ? assign.Right : null;
        }

        var source = DocumentSource(shaper);
        var otherSource = DocumentSource(other);
        return source != null
               && otherSource != null
               && Microsoft.EntityFrameworkCore.Query.ExpressionEqualityComparer.Instance.Equals(source, otherSource);
    }

    // The one-pass form of a whole entity wrapped in client code: the cursor yields the entity (or, tracked, the entity with its deferred
    // tracking), and the shaper replays the tracking and runs the wrapper around the resulting entity.
    private MongoProjectionStreamingPlanner.Plan? TryBuildWrappedEntityPlan(
        MongoQueryExpression mongoQueryExpression,
        IEntityType rootEntityType,
        Expression injectedBody,
        QueryTrackingBehavior trackingBehavior)
    {
        if (!StreamingEligibility.IsEligible(rootEntityType, GetStreamingLookupCollections(mongoQueryExpression))
            || mongoQueryExpression.Select.HasBareJoinInnerEntityLeaf
            || !AllPendingLookupsAreStreamable(mongoQueryExpression))
        {
            return null;
        }

        var locator = new WholeEntityLocator(rootEntityType.ClrType);
        locator.Visit(injectedBody);

        // The wrapper may use the entity more than once (`new Dto(c) { City = c.City }`), each use its own materializer block. This route has
        // no `$project`, so (ReadsSameDocument) every one of them reads the row's own document: one entity serves them all. The block that
        // carries the Includes (at most one may) is the entity; the others are only less complete views of it. A ThenInclude the rewriter is
        // not given the plans for throws NativeTranslationNotSupportedException below, and the query keeps the DOM shaper.
        if (locator.Found.Count == 0
            || locator.Found.Any(found => found.Type != locator.Found[0].Type)
            || locator.Found.Count(found => found is IncludeExpression) > 1
            || locator.Found.Skip(1).Any(found => !ReadsSameDocument(found, locator.Found[0])))
        {
            return null;
        }

        var entityShaper = locator.Found.FirstOrDefault(found => found is IncludeExpression) ?? locator.Found[0];
        var tracked = trackingBehavior is QueryTrackingBehavior.TrackAll or QueryTrackingBehavior.NoTrackingWithIdentityResolution;
        var entityType = entityShaper.Type;
        var reader = Expression.Parameter(typeof(IBsonReader), "__reader");
        var context = Expression.Parameter(typeof(BsonDeserializationContext), "__context");

        Expression onePass;
        try
        {
            onePass = new MongoStreamingEntityMaterializerRewriter(
                    rootEntityType, tracked, GetStreamingLookupCollections(mongoQueryExpression), collectionAliases: GetStreamingCollectionAliases(mongoQueryExpression))
                .Rewrite(entityShaper, reader, context);
        }
        catch (NativeTranslationNotSupportedException)
        {
            return null;
        }

        var queryContext = QueryCompilationContext.QueryContextParameter;
        Type rowType;
        Expression readerBody;
        Expression entityOfRow;
        ParameterExpression row;
        if (tracked)
        {
            rowType = typeof(MongoMaterializedRow<>).MakeGenericType(entityType);
            row = Expression.Parameter(rowType, "row");
            var mongoQueryContext = Expression.Convert(queryContext, typeof(MongoQueryContext));
            var entity = Expression.Variable(entityType, "entity");
            readerBody = Expression.Block(
                rowType,
                [entity],
                Expression.Call(mongoQueryContext, typeof(MongoQueryContext).GetMethod(nameof(MongoQueryContext.BeginDeferral), BindingFlags.NonPublic | BindingFlags.Instance)!),
                Expression.Assign(entity, onePass),
                Expression.New(
                    rowType.GetConstructor([entityType, typeof(object)])!,
                    entity,
                    Expression.Call(
                        mongoQueryContext,
                        typeof(MongoQueryContext).GetMethod(nameof(MongoQueryContext.EndDeferral), BindingFlags.NonPublic | BindingFlags.Instance)!,
                        Expression.Convert(entity, typeof(object)))));

            var rowShaper = typeof(MongoEntityMaterializerSerializer<>).MakeGenericType(entityType)
                .GetField(nameof(MongoEntityMaterializerSerializer<object>.RowShaper))!.GetValue(null)!;
            entityOfRow = Expression.Invoke(Expression.Constant(rowShaper), queryContext, row);
        }
        else
        {
            rowType = entityType;
            row = Expression.Parameter(rowType, "row");
            readerBody = onePass;
            entityOfRow = row;
        }

        Expression wrapper;
        if (locator.Found.Count == 1)
        {
            wrapper = ReplacingExpressionVisitor.Replace(entityShaper, entityOfRow, injectedBody);
        }
        else
        {
            // Read the row once (a tracked row's tracking is replayed when it is read), then use it everywhere the entity was.
            var sharedEntity = Expression.Variable(entityType, "sharedEntity");
            wrapper = injectedBody;
            foreach (var found in locator.Found)
            {
                wrapper = ReplacingExpressionVisitor.Replace(found, sharedEntity, wrapper);
            }

            wrapper = Expression.Block(wrapper.Type, [sharedEntity], Expression.Assign(sharedEntity, entityOfRow), wrapper);
        }

        var shaper = Expression.Lambda(wrapper, queryContext, row).Compile();
        var rowReader = Expression.Lambda(readerBody, queryContext, reader, context).Compile();

        return new MongoProjectionStreamingPlanner.Plan(rowType, shaper, rowReader, injectedBody.Type, TracksEntities: tracked);
    }

    /// <summary>
    /// The compile-time native-vs-driver gate. Returns a <see cref="MongoPipelineFactory"/> for native execution,
    /// or <see langword="null"/> for driver-LINQ (always under DriverLinq; on a lowering failure under Native).
    /// Under NativeOnly a lowering failure throws.
    /// </summary>
    private static MongoPipelineFactory? TryBuildNativeFactory(
        MongoQueryProvider mode,
        MongoQueryExpression mongoQueryExpression)
    {
        if (mode == MongoQueryProvider.DriverLinq)
        {
            return null;
        }

        // Scalar aggregates are native but built by VisitProjectedQuery's ScalarAggregate arm, so decline them here. An unbound
        // vector search classifies as Fallback, so the lowerer is never reached without a $vectorSearch slot.
        if (ClassifyNativeDisposition(mongoQueryExpression, mode) != NativeDisposition.Native
            || mongoQueryExpression.Select.Route == NativeRoute.ScalarAggregate)
        {
            ThrowIfNativeOnlyForbidsFallback(mode, "Query is not natively representable");
            return null;
        }

        return TryBuildPipeline(mongoQueryExpression, mode);
    }

    private static MongoPipelineFactory? TryBuildPipeline(MongoQueryExpression mongoQueryExpression, MongoQueryProvider mode)
    {
        try
        {
            var stages = new MongoSelectLowerer().Lower(mongoQueryExpression);
            return MongoPipelineFactory.Create(stages, new MongoQueryLanguageRenderer());
        }
        catch (NativeTranslationNotSupportedException) when (mode != MongoQueryProvider.NativeOnly)
        {
            return null;
        }
    }

    // Runs a native scalar-aggregate pipeline with the empty-input contract. Returns ScalarAggregateEnumerable (sync + async) because EF picks
    // Single or SingleAsync by IsAsync and SingleAsync needs an IAsyncEnumerable<TResult>. Nothing runs until the first MoveNext, where the
    // cancellation token, concurrency detector and QueryCanceled/QueryIterationFailed logging apply as they do for QueryingEnumerable.
    private static ScalarAggregateEnumerable<TResult> ExecuteAggregate<TEntity, TResult>(
        QueryContext queryContext,
        IReadOnlyEntityType entityType,
        BsonSerializerFactory bsonSerializerFactory,
        MongoQueryExpression queryExpression,
        Type contextType,
        bool threadSafetyChecksEnabled,
        MongoCardinality cardinality,
        MongoPipelineFactory nativeFactory,
        IBsonSerializer? kindAwareScalarSerializer)
        => new((MongoQueryContext)queryContext, contextType, threadSafetyChecksEnabled,
            () => ComputeAggregate<TEntity, TResult>(
                queryContext, entityType, bsonSerializerFactory, queryExpression, cardinality, nativeFactory, kindAwareScalarSerializer));

    private static TResult ComputeAggregate<TEntity, TResult>(
        QueryContext queryContext,
        IReadOnlyEntityType entityType,
        BsonSerializerFactory bsonSerializerFactory,
        MongoQueryExpression queryExpression,
        MongoCardinality cardinality,
        MongoPipelineFactory nativeFactory,
        IBsonSerializer? kindAwareScalarSerializer)
    {
        var (mongoQueryContext, executableQuery) = TranslateQuery<TEntity>(
            queryContext, entityType, bsonSerializerFactory, queryExpression, ResultCardinality.Single,
            nativeFactory, streaming: false, static (_, _) => Expression.Empty());

        using var rows = mongoQueryContext.MongoClient
            .Execute<BsonDocument>(executableQuery, out var log)
            .GetEnumerator();

        TResult value;
        try
        {
            if (rows.MoveNext())
            {
                var doc = rows.Current;

                // A non-nullable Min/Max reduced {_v: operand} documents: a MISSING winner reads default and a null one
                // throws, as on driver-LINQ; a value reads like a bare reduction's.
                var wrapped = NativeAggregateReadBack.ReducesWrappedValue(cardinality);
                var wrappedValue = wrapped ? NativeAggregateReadBack.ReadWrappedValue(doc[BsonValueSerializer.ScalarField], typeof(TResult)) : null;

                // Any/All are presence-only: Any's $match holds the predicate; All's holds the negated predicate,
                // so a surviving row means All is false.
                if (cardinality.PresenceOnly)
                {
                    value = (TResult)cardinality.PresentValue!;
                }
                else if (wrapped && wrappedValue is null)
                {
                    value = default!;
                }
                else
                {
                    var scalarDoc = wrapped ? new BsonDocument(BsonValueSerializer.ScalarField, wrappedValue) : doc;
                    value = kindAwareScalarSerializer != null
                        ? DeserializeKindAwareScalar<TResult>(scalarDoc, kindAwareScalarSerializer)
                        : DeserializeScalar<TResult>(scalarDoc);
                }
            }
            else
            {
                value = cardinality.EmptyBehavior switch
                {
                    MongoEmptyAggregateBehavior.DefaultValue => (TResult)cardinality.EmptyValue!,
                    MongoEmptyAggregateBehavior.ReturnNull => default!,
                    MongoEmptyAggregateBehavior.Throw => throw new InvalidOperationException(
                        "Sequence contains no elements"),
                    _ => throw new InvalidOperationException("Sequence contains no elements")
                };
            }
        }
        finally
        {
            log();
        }

        return value;
    }

    private sealed class ScalarAggregateEnumerable<T>(
        MongoQueryContext queryContextArg,
        Type contextTypeArg,
        bool threadSafetyChecksEnabledArg,
        Func<T> computeArg) : IEnumerable<T>, IAsyncEnumerable<T>
    {
        private readonly MongoQueryContext queryContext = queryContextArg;
        private readonly Type contextType = contextTypeArg;
        private readonly bool threadSafetyChecksEnabled = threadSafetyChecksEnabledArg;
        private readonly Func<T> compute = computeArg;

        public IEnumerator<T> GetEnumerator()
            => new Enumerator(this, default, isAsync: false);

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();

        public IAsyncEnumerator<T> GetAsyncEnumerator(System.Threading.CancellationToken cancellationToken = default)
            => new Enumerator(this, cancellationToken, isAsync: true);

        private sealed class Enumerator(ScalarAggregateEnumerable<T> owner, System.Threading.CancellationToken cancellationToken, bool isAsync)
            : IEnumerator<T>, IAsyncEnumerator<T>
        {
            private readonly IConcurrencyDetector? _concurrencyDetector =
                owner.threadSafetyChecksEnabled ? owner.queryContext.ConcurrencyDetector : null;

            private bool _done;

            public T Current { get; private set; } = default!;

            object? System.Collections.IEnumerator.Current => Current;

            public bool MoveNext()
            {
                try
                {
                    using var _ = _concurrencyDetector?.EnterCriticalSection();

                    if (isAsync)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                    }

                    if (_done)
                    {
                        Current = default!;
                        return false;
                    }

                    _done = true;
                    Current = owner.compute();
                    return true;
                }
                catch (Exception exception)
                {
                    var logger = owner.queryContext.QueryLogger;
                    if (isAsync
                            ? owner.queryContext.ExceptionDetector.IsCancellation(exception, cancellationToken)
                            : owner.queryContext.ExceptionDetector.IsCancellation(exception))
                    {
                        logger.QueryCanceled(owner.contextType);
                    }
                    else
                    {
                        logger.QueryIterationFailed(owner.contextType, exception);
                    }

                    throw;
                }
            }

            public ValueTask<bool> MoveNextAsync()
            {
                try
                {
                    return new ValueTask<bool>(MoveNext());
                }
                catch (Exception exception)
                {
                    return new ValueTask<bool>(Task.FromException<bool>(exception));
                }
            }

            public void Reset() => throw new NotSupportedException();

            public void Dispose()
            {
            }

            public ValueTask DisposeAsync() => default;
        }
    }

    // Reads a Min/Max "v" field holding a Local-kind DateTime property's stored value through the TResult serializer
    // with that property's kind (BsonTypeMapper would return Kind=Utc), built at compile time. BSON null is Min/Max over
    // all-null values (see ReadNullScalar).
    private static TResult DeserializeKindAwareScalar<TResult>(BsonDocument doc, IBsonSerializer serializer)
    {
        var bsonValue = doc[BsonValueSerializer.ScalarField];
        if (bsonValue.IsBsonNull)
        {
            return ReadNullScalar<TResult>();
        }

        var serializationInfo = new BsonSerializationInfo(BsonValueSerializer.ScalarField, serializer, serializer.ValueType);
        var value = serializationInfo.DeserializeValue(bsonValue);

        // The property's serializer yields its own CLR type (e.g. int? for a Max over an int? property); TResult may
        // differ only by nullability.
        return value is TResult typed
            ? typed
            : (TResult)Convert.ChangeType(value, Nullable.GetUnderlyingType(typeof(TResult)) ?? typeof(TResult));
    }

    // A non-empty aggregate's BSON null: null for a nullable/reference TResult. For a non-nullable value type it is an Average with no numeric
    // row (malformed document), which driver-LINQ rejected (FormatException): throw EF's "Nullable object must have a value.", not read 0.
    private static TResult ReadNullScalar<TResult>()
        => typeof(TResult).IsValueType && Nullable.GetUnderlyingType(typeof(TResult)) is null
            ? throw new InvalidOperationException("Nullable object must have a value.")
            : default!;

    private static TResult DeserializeScalar<TResult>(BsonDocument doc)
    {
        var bsonValue = doc[BsonValueSerializer.ScalarField];
        var mapped = BsonTypeMapper.MapToDotNetValue(bsonValue);

        // A non-empty aggregate can yield BSON null (e.g. Min over all-null values); Convert.ChangeType throws for null.
        if (mapped is null)
        {
            return ReadNullScalar<TResult>();
        }

        var targetType = Nullable.GetUnderlyingType(typeof(TResult)) ?? typeof(TResult);
        var converted = targetType.IsInstanceOfType(mapped) ? mapped : ConvertNumericNarrowing(mapped, targetType);

        return (TResult)converted!;
    }

    // $sum widens past int32/int64 server-side. LINQ's Sum is checked, so a total that doesn't fit the CLR type throws OverflowException
    // (divergence: a total overflowing only in an intermediate partial sum would have thrown in BCL Sum).
    private static object ConvertNumericNarrowing(object mapped, Type targetType) => mapped switch
    {
        long l when targetType == typeof(int) => checked((int)l),
        double d when targetType == typeof(int) => checked((int)d),
        double d when targetType == typeof(long) => checked((long)d),
        _ => Convert.ChangeType(mapped, targetType)
    };

    private static void ThrowIfNativeOnlyForbidsFallback(MongoQueryProvider mode, string reason)
    {
        if (mode == MongoQueryProvider.NativeOnly)
        {
            throw new NativeTranslationNotSupportedException(
                $"{reason} and MongoQueryProvider.NativeOnly forbids the driver-LINQ fallback.");
        }
    }

    /// <summary>
    /// The single source of truth for the is-native gate decision. Pure, so it is unit-testable.
    /// </summary>
    internal static NativeDisposition ClassifyNativeDisposition(
        NativeRoute route,
        bool isFallbackWrongData,
        bool hasUnboundVectorSearch,
        MongoQueryProvider mode)
    {
        // Checked first: wrong-data fallback hard-declines except under explicit DriverLinq.
        if (mode != MongoQueryProvider.DriverLinq && isFallbackWrongData)
        {
            return NativeDisposition.HardDecline;
        }

        if (route == NativeRoute.Fallback || hasUnboundVectorSearch)
        {
            return NativeDisposition.Fallback;
        }

        return NativeDisposition.Native;
    }

    /// <summary>
    /// Gathers the is-native signals from <paramref name="q"/> and classifies. Vector search presence is read
    /// from the captured chain (the call is lifted out before the Select is built) and paired with the bound slot.
    /// </summary>
    private static NativeDisposition ClassifyNativeDisposition(MongoQueryExpression q, MongoQueryProvider mode)
        => ClassifyNativeDisposition(
            q.Select.Route,
            q.Select.IsFallbackWrongData,
            q.CapturedExpression.ContainsVectorSearch() && q.Select.VectorSearch is null,
            mode);

    /// <summary>
    /// Streaming gate (not native-vs-driver): whether every pending lookup is one the streaming reader reads (a reference from a root-level
    /// <c>_lookup_&lt;Nav&gt;</c> field, a collection Include's array, a ThenInclude) or one it can skip because no shaper reads it
    /// (<see cref="IsUnreadLookup"/>). A lookup that is neither stays on DOM.
    /// <para>
    /// Also not streamable when the looked-up target has an eager-loaded (e.g. owned) navigation of its own:
    /// <c>MongoStreamingEntityMaterializerRewriter</c> would throw, whereas DOM handles it and lets the shape
    /// succeed under NativeOnly.
    /// </para>
    /// </summary>
    private bool AllPendingLookupsAreStreamable(MongoQueryExpression mongoQueryExpression)
    {
        var referenceLookups = mongoQueryExpression.GetStreamingReferenceLookups();

        if (mongoQueryExpression.IsJoinQuery
            && referenceLookups.Count < mongoQueryExpression.InnerCollections.Count)
        {
            return false;
        }

        // TargetEntityType, not Navigation.TargetEntityType: a navigation-less Join hop is also a streamable
        // reference, and its Navigation is null.
        return referenceLookups.All(lookup =>
            lookup.IsStreamableReference
            || IsFlattenedCollectionJoin(lookup)
            || IsStreamableCollectionLookup(lookup, mongoQueryExpression.CollectionExpression.EntityType)
            || IsStreamableThenIncludeLookup(lookup, referenceLookups)
            || IsUnreadLookup(lookup));
    }

    /// <summary>
    /// A <c>$lookup</c> that is in the pipeline for the query's own sake and that no shaper reads: a join (<c>ForceUnwind</c>: it contributes rows and a
    /// document under its alias the whole-entity reader skips, including a hop onto an earlier join's output), or an array a predicate, ordering or
    /// aggregate uses (a correlated keyed array, the unfiltered array behind a <c>Count</c>). An Include is never one of these: a reference or collection
    /// the shaper includes is one of the shapes above, or the reader declines it.
    /// </summary>
    private bool IsUnreadLookup(LookupExpression lookup)
        => (lookup.ForceUnwind && !(lookup.Navigation is { } navigation && _shaperIncludes.Contains(navigation)))
           || lookup.IsBareCountSizeSource
           || (lookup.IsCorrelatedArraySource && !lookup.ForceUnwind);

    // The navigations the query's shaper includes, found when the shaper is compiled.
    private HashSet<INavigationBase> _shaperIncludes = [];

    private sealed class IncludedNavigationFinder : System.Linq.Expressions.ExpressionVisitor
    {
        private readonly HashSet<INavigationBase> _found = [];

        public static HashSet<INavigationBase> Find(Expression shaper)
        {
            var finder = new IncludedNavigationFinder();
            finder.Visit(shaper);
            return finder._found;
        }

        protected override Expression VisitExtension(Expression node)
        {
            if (node is IncludeExpression { Navigation: { } navigation })
            {
                _found.Add(navigation);
            }

            return base.VisitExtension(node);
        }
    }

    /// <summary>
    /// A <c>ThenInclude</c> the streaming reader can read off a streamable reference Include (<c>Include(d =&gt; d.Order).ThenInclude(o =&gt; o.Customer)</c>):
    /// <list type="bullet">
    /// <item>a reference with a lookup of its own at the document's root, whose key is a field of its parent's target
    /// (<c>_lookup_Order.CustomerID</c>), or</item>
    /// <item>a collection read from an array inside its parent's target (<c>_lookup_Customer._lookup_Orders</c>).</item>
    /// </list>
    /// Either is plain (no pipeline, not unwound) and sits at the alias its navigation names, under its parent's alias; the parent is itself streamable.
    /// </summary>
    private static bool IsStreamableThenIncludeLookup(LookupExpression lookup, IReadOnlyList<LookupExpression> all)
        => FindThenIncludeParent(lookup, all) != null;

    private static LookupExpression? FindThenIncludeParent(LookupExpression lookup, IReadOnlyList<LookupExpression> all)
    {
        if (lookup.Navigation is not { } navigation
            || lookup.IsCorrelatedArraySource
            || lookup.HasPipeline
            || navigation.TargetEntityType.IsOwned()
            || !StreamingEligibility.IsEligibleLookupElement(navigation.TargetEntityType))
        {
            return null;
        }

        var alias = LookupExpression.GetLookupAlias(navigation);
        foreach (var parent in all)
        {
            if (parent == lookup || parent.Navigation is not { IsCollection: false } parentNavigation)
            {
                continue;
            }

            if (!(navigation.DeclaringEntityType.IsAssignableFrom(parentNavigation.TargetEntityType)
                  || IsOwnedWithin(navigation.DeclaringEntityType, parentNavigation.TargetEntityType))
                || !(parent.IsStreamableReference || IsStreamableThenIncludeLookup(parent, all)))
            {
                continue;
            }

            if (navigation.IsCollection
                    ? !lookup.ForceUnwind && lookup.As == parent.As + "." + alias
                    : IsLookupAliasOf(lookup.As, alias) && lookup.LocalField.StartsWith(parent.As + ".", StringComparison.Ordinal))
            {
                return parent;
            }
        }

        return null;
    }

    /// <summary>
    /// A join onto a collection navigation (<c>Customers.Join(Orders, …)</c>): the <c>$lookup</c> is unwound, so each row carries one joined document under
    /// its alias. The whole-entity shaper reads the root document only and skips that element; a join's inner entity that a query returns is read as a
    /// projection leaf instead (<c>HasBareJoinInnerEntityLeaf</c>), never by this shaper.
    /// </summary>
    private static bool IsFlattenedCollectionJoin(LookupExpression lookup)
        => lookup is { Navigation.IsCollection: true, ForceUnwind: true, HasPipeline: false, IsCorrelatedArraySource: false };

    // The alias a navigation's lookup has, or that with the suffix `AddLookup` gives a second lookup of the same navigation (`_lookup_Leaf_1`).
    private static bool IsLookupAliasOf(string actual, string alias)
        => actual == alias
           || (actual.StartsWith(alias + "_", StringComparison.Ordinal) && actual.Length > alias.Length + 1
               && actual.AsSpan(alias.Length + 1).IndexOfAnyExceptInRange('0', '9') < 0);

    /// <summary>The alias of each ThenInclude reference whose lookup is not at its navigation's own alias, by its parent reference.</summary>
    internal static IReadOnlyDictionary<(INavigation Parent, INavigation Nested), string> GetStreamingNestedAliases(MongoQueryExpression mongoQueryExpression)
    {
        var lookups = mongoQueryExpression.GetStreamingReferenceLookups();
        var aliases = new Dictionary<(INavigation, INavigation), string>();
        foreach (var lookup in lookups)
        {
            if (lookup.Navigation is { IsCollection: false } navigation
                && !lookup.IsStreamableReference
                && FindThenIncludeParent(lookup, lookups) is { Navigation: { } parent }
                && lookup.As != LookupExpression.GetLookupAlias(navigation))
            {
                aliases[(parent, navigation)] = lookup.As;
            }
        }

        return aliases;
    }

    // Whether `owned` is owned, through a chain of owned references, by `owner` (a ThenInclude through an owned navigation: `b.Address.Region`).
    private static bool IsOwnedWithin(IEntityType owned, IEntityType owner)
    {
        for (var current = owned; current.IsOwned();)
        {
            if (current.FindOwnership() is not { IsUnique: true, PrincipalEntityType: var principal })
            {
                return false;
            }

            if (owner.IsAssignableFrom(principal))
            {
                return true;
            }

            current = principal;
        }

        return false;
    }

    private static IReadOnlyCollection<INavigation> GetStreamingThenIncludeReferences(MongoQueryExpression mongoQueryExpression)
    {
        var lookups = mongoQueryExpression.GetStreamingReferenceLookups();
        return lookups
            .Where(lookup => lookup.Navigation is { IsCollection: false } && !lookup.IsStreamableReference
                             && FindThenIncludeParent(lookup, lookups) != null)
            .Select(lookup => lookup.Navigation!)
            .ToList();
    }

    /// <summary>
    /// A collection Include the streaming reader can read: a plain (no pipeline, not unwound, not renamed) <c>$lookup</c> array at the
    /// navigation's own alias, off the root entity, whose target is a plain entity (see <see cref="StreamingEligibility.IsEligibleLookupElement"/>).
    /// Filtered or paged includes (a pipeline), ThenInclude (a prefixed, transitive lookup) and correlated arrays are none of these and stay DOM.
    /// </summary>
    private static bool IsStreamableCollectionLookup(LookupExpression lookup, IEntityType rootEntityType)
        => lookup is { Navigation: { IsCollection: true } navigation, IsCorrelatedArraySource: false, ForceUnwind: false }
           && IsPlainOrPagedOrNestedCollectionArray(lookup, navigation)
           && !navigation.TargetEntityType.IsOwned()
           && navigation.DeclaringEntityType.IsAssignableFrom(rootEntityType)
           && StreamingEligibility.IsEligibleLookupElement(navigation.TargetEntityType);

    // The array sits at the navigation's own alias, unwound by nothing. A sub-pipeline is admitted only when it came from a sorted or paged
    // Include or from ThenInclude's nested lookups: neither changes what an element looks like, so the same reader applies. The others
    // (a discriminator narrowing, a correlated reducer, a filtered join) stay on the DOM shaper.
    private static bool IsPlainOrPagedOrNestedCollectionArray(LookupExpression lookup, INavigation navigation)
        => lookup.IsNativeCollectionLookup
           // The Include's array renamed to leave the plain alias to an unfiltered array a Count reads.
           || (lookup.RenamedToAvoidJoinCollision && !lookup.HasPipeline)
           || (!lookup.ForceUnwind
               && (lookup.As == LookupExpression.GetLookupAlias(navigation) || lookup.RenamedToAvoidJoinCollision)
               && lookup.PipelineKind is LookupPipelineKind.FilteredInclude or LookupPipelineKind.NestedInclude or LookupPipelineKind.DiscriminatorNarrowed);

    /// <summary>The alias each streamable collection Include's array sits under, where it is not the navigation's own (see <see cref="LookupExpression.RenamedToAvoidJoinCollision"/>).</summary>
    internal static IReadOnlyDictionary<INavigation, string> GetStreamingCollectionAliases(MongoQueryExpression mongoQueryExpression)
    {
        var rootEntityType = mongoQueryExpression.CollectionExpression.EntityType;
        var aliases = new Dictionary<INavigation, string>();
        foreach (var lookup in mongoQueryExpression.GetStreamingReferenceLookups())
        {
            if (IsStreamableCollectionLookup(lookup, rootEntityType) && lookup.As != LookupExpression.GetLookupAlias(lookup.Navigation!))
            {
                aliases[lookup.Navigation!] = lookup.As;
            }
        }

        return aliases;
    }

    /// <summary>The collection navigations of the query's streamable collection lookups (see <see cref="IsStreamableCollectionLookup"/>).</summary>
    internal static IReadOnlyCollection<INavigation> GetStreamingLookupCollections(MongoQueryExpression mongoQueryExpression)
    {
        var rootEntityType = mongoQueryExpression.CollectionExpression.EntityType;
        var lookups = mongoQueryExpression.GetStreamingReferenceLookups();
        return lookups
            .Where(lookup => IsStreamableCollectionLookup(lookup, rootEntityType)
                             || (lookup.Navigation is { IsCollection: true } && FindThenIncludeParent(lookup, lookups) != null))
            .Select(lookup => lookup.Navigation!)
            .ToList();
    }

    internal static (MongoQueryContext, MongoExecutableQuery) TranslateQuery<TEntity>(
        QueryContext queryContext,
        IReadOnlyEntityType entityType,
        BsonSerializerFactory bsonSerializerFactory,
        MongoQueryExpression queryExpression,
        ResultCardinality resultCardinality,
        MongoPipelineFactory? nativeFactory,
        bool streaming,
        Func<MongoEFToLinqTranslatingExpressionVisitor, Expression?, Expression> translate,
        Func<MongoQueryContext, IBsonSerializer>? outputSerializerFactory = null)
    {
        var mongoQueryContext = (MongoQueryContext)queryContext;
        var collection = mongoQueryContext.MongoClient.GetCollection<TEntity>(queryExpression.CollectionExpression.CollectionName);

        var transaction = mongoQueryContext.Context.Database.CurrentTransaction as MongoTransaction;
        var aggregateOptions = queryExpression.Comment == null ? null : new AggregateOptions { Comment = queryExpression.Comment };

        if (nativeFactory != null)
        {
            // A deferred stage slot ($vectorSearch) is built during Build and records state (e.g. for the
            // zero-results warning) that the executor reads back from AdditionalState.
            var additionalState = new Dictionary<string, object>();
            var pipeline = nativeFactory.Build(new MongoNativeBuildContext(
                GetParameterValues(queryContext),
                bsonSerializerFactory,
                mongoQueryContext.QueryLogger,
                additionalState));

            var queryable = transaction == null
                ? collection.AsQueryable(aggregateOptions)
                : collection.AsQueryable(transaction.Session, aggregateOptions);
            var nativeExecutable = new MongoExecutableQuery(
                Expression.Empty(),
                resultCardinality,
                (IMongoQueryProvider)queryable.Provider,
                collection.CollectionNamespace,
                new(additionalState))
            {
                NativePipeline = pipeline,
                AggregateOptions = aggregateOptions,
                Session = transaction?.Session,
                Streaming = streaming,
                // Built from the live context because Deserialize runs during cursor creation (batch 1) and must
                // see this execution's state manager.
                OutputSerializer = outputSerializerFactory?.Invoke(mongoQueryContext)
            };

            return (mongoQueryContext, nativeExecutable);
        }

        var driverQueryable = transaction == null
            ? collection.AsQueryable(aggregateOptions)
            : collection.AsQueryable(transaction.Session, aggregateOptions);
        var source = driverQueryable.As((IBsonSerializer<TEntity>)bsonSerializerFactory.GetEntitySerializer(entityType));

        var innerSources = new Dictionary<IEntityType, Expression>();
        if (queryExpression.IsJoinQuery)
        {
            foreach (var (innerEntityType, innerCollectionExpression) in queryExpression.InnerCollections)
            {
                innerSources[innerEntityType] = CreateInnerSource(
                    mongoQueryContext, bsonSerializerFactory, innerEntityType, innerCollectionExpression.CollectionName, transaction);
            }
        }

        var queryTranslator = new MongoEFToLinqTranslatingExpressionVisitor(
            queryContext, source.Expression, bsonSerializerFactory, queryExpression.GetPendingLookups(), innerSources);
        var translatedQuery = translate(queryTranslator, queryExpression.CapturedExpression);

        var executableQuery = new MongoExecutableQuery(
            translatedQuery,
            resultCardinality,
            (IMongoQueryProvider)source.Provider,
            collection.CollectionNamespace,
            new(queryTranslator.AdditionalState))
        {
            AggregateOptions = aggregateOptions
        };

        return (mongoQueryContext, executableQuery);
    }

    // The query tags become the aggregate command's comment, which the server records in the profiler, currentOp
    // and slow-query log. Tags are separated by a blank line, as EF's relational providers separate them, so two tags
    // "A" and "B" don't read as the one tag "A\nB". Line endings are normalized to "\n" so the comment is the same
    // whatever platform built the tag.
    private static BsonString? CreateQueryComment(ICollection<string> tags)
        => tags.Count == 0
            ? null
            : new BsonString(string.Join("\n\n", tags.Select(t => t.Replace("\r\n", "\n").Replace('\r', '\n'))));

    // EF8/EF9 expose ParameterValues; EF10 renamed it to Parameters.
    private static IReadOnlyDictionary<string, object?> GetParameterValues(QueryContext queryContext)
#if EF8 || EF9
        => queryContext.ParameterValues;
#else
        => queryContext.Parameters;
#endif

    private static Action<MongoQueryContext, MongoExecutableQuery>? GetOnZeroResultsAction(MongoQueryExpression queryExpression)
    {
        if (queryExpression.CapturedExpression is MethodCallExpression methodCallExpression)
        {
            if (methodCallExpression.Method.Name == "Select" && methodCallExpression.Arguments is [MethodCallExpression mce, _])
            {
                methodCallExpression = mce;
            }

            if (methodCallExpression.IsVectorSearch())
            {
                return (qc, eq) => qc.QueryLogger.VectorSearchReturnedZeroResults(
                    (IProperty)eq.AdditionalState[MongoExecutableQuery.VectorQueryProperty],
                    (string)eq.AdditionalState[MongoExecutableQuery.VectorQueryIndexName]);
            }
        }

        return null;
    }

    private static QueryingEnumerable<TResult, TResult> ExecuteProjectedQuery<TSource, TResult>(
        QueryContext queryContext,
        IReadOnlyEntityType entityType,
        BsonSerializerFactory bsonSerializerFactory,
        MongoQueryExpression queryExpression,
        Type contextType,
        bool threadSafetyChecksEnabled,
        ResultCardinality resultCardinality)
    {
        var (mongoQueryContext, executableQuery) = TranslateQuery<TSource>(
            queryContext, entityType, bsonSerializerFactory, queryExpression, resultCardinality,
            nativeFactory: null, streaming: false,
            (translator, expression) => translator.TranslateProjected(expression));

        return new QueryingEnumerable<TResult, TResult>(
            mongoQueryContext,
            executableQuery,
            (_, e) => e,
            contextType,
            standAloneStateManager: false,
            threadSafetyChecksEnabled,
            GetOnZeroResultsAction(queryExpression));
    }

    // TSource is TResult for an untracked one-pass query, MongoMaterializedRow<TResult> for a tracked one, otherwise BsonDocument; the one
    // compiled shaper matches it.
    private static QueryingEnumerable<TSource, TResult> ExecuteShapedQuery<TSource, TEntity, TResult>(
        QueryContext queryContext,
        IReadOnlyEntityType entityType,
        BsonSerializerFactory bsonSerializerFactory,
        MongoQueryExpression queryExpression,
        Func<QueryContext, TSource, TResult> shaper,
        Type contextType,
        bool standAloneStateManager,
        bool threadSafetyChecksEnabled,
        ResultCardinality resultCardinality,
        MongoPipelineFactory? nativeFactory,
        bool streaming,
        Func<QueryContext, IBsonReader, BsonDeserializationContext, TResult>? onePassShaper,
        Func<TSource, bool>? isDropped)
    {
        Func<MongoQueryContext, IBsonSerializer>? outputSerializerFactory =
            onePassShaper is null
                ? null
                : typeof(TSource) == typeof(TResult)
                    ? qc => new MongoUntrackedEntitySerializer<TResult>(onePassShaper, qc)
                    : qc => new MongoEntityMaterializerSerializer<TResult>(onePassShaper, qc);

        var mongoQueryContext = (MongoQueryContext)queryContext;

        // Translated (and, natively, the pipeline built) at first MoveNext, so failures surface at enumeration and are logged.
        return new QueryingEnumerable<TSource, TResult>(
            mongoQueryContext,
            () => TranslateQuery<TEntity>(
                queryContext, entityType, bsonSerializerFactory, queryExpression, resultCardinality,
                nativeFactory, streaming,
                (translator, expression) => translator.Translate(expression, resultCardinality),
                outputSerializerFactory).Item2,
            shaper,
            contextType,
            standAloneStateManager,
            threadSafetyChecksEnabled,
            GetOnZeroResultsAction(queryExpression),
            isDropped);
    }

    // A native scalar projection read straight off the cursor: the cursor yields TRow (typed slots, see MongoProjectedRow), and the shaper
    // turns each into the projection's TResult when the enumerator reaches it. The row reader has no per-query state, so the serializer
    // only needs the query context to defer a malformed row's failure to that row (as for the entity serializers).
    private static QueryingEnumerable<TRow, TResult> ExecuteProjectedRows<TRow, TEntity, TResult>(
        QueryContext queryContext,
        IReadOnlyEntityType entityType,
        BsonSerializerFactory bsonSerializerFactory,
        MongoQueryExpression queryExpression,
        Func<QueryContext, TRow, TResult> shaper,
        Type contextType,
        bool threadSafetyChecksEnabled,
        ResultCardinality resultCardinality,
        MongoPipelineFactory nativeFactory,
        Func<QueryContext, IBsonReader, BsonDeserializationContext, TRow> rowReader,
        bool tracksEntities,
        bool standAloneStateManager)
    {
        var mongoQueryContext = (MongoQueryContext)queryContext;

        return new QueryingEnumerable<TRow, TResult>(
            mongoQueryContext,
            () => TranslateQuery<TEntity>(
                queryContext, entityType, bsonSerializerFactory, queryExpression, resultCardinality,
                nativeFactory, streaming: true,
                (translator, expression) => translator.Translate(expression, resultCardinality),
                qc => tracksEntities
                    ? new MongoTrackedProjectionSerializer<TRow>(rowReader, qc)
                    : new MongoUntrackedEntitySerializer<TRow>(rowReader, qc)).Item2,
            shaper,
            contextType,
            standAloneStateManager,
            threadSafetyChecksEnabled,
            GetOnZeroResultsAction(queryExpression));
    }

    private static readonly MethodInfo ExecuteProjectedRowsMethodInfo =
        typeof(MongoShapedQueryCompilingExpressionVisitor)
            .GetTypeInfo()
            .DeclaredMethods
            .Single(m => m.Name == nameof(ExecuteProjectedRows));

#if !EF8
    private static readonly MethodInfo MongoBulkExecuteMethodInfo =
        typeof(MongoBulkOperationExecutor)
            .GetTypeInfo()
            .DeclaredMethods
            .Single(m => m.Name == nameof(MongoBulkOperationExecutor.Execute));

    private static readonly MethodInfo MongoBulkExecuteAsyncMethodInfo =
        typeof(MongoBulkOperationExecutor)
            .GetTypeInfo()
            .DeclaredMethods
            .Single(m => m.Name == nameof(MongoBulkOperationExecutor.ExecuteAsync));

#endif

    private static readonly MethodInfo ExecuteShapedQueryMethodInfo =
        typeof(MongoShapedQueryCompilingExpressionVisitor)
            .GetTypeInfo()
            .DeclaredMethods
            .Single(m => m.Name == nameof(ExecuteShapedQuery));

    private static readonly MethodInfo ExecuteAggregateMethodInfo =
        typeof(MongoShapedQueryCompilingExpressionVisitor)
            .GetTypeInfo()
            .DeclaredMethods
            .Single(m => m.Name == nameof(ExecuteAggregate));

    private static readonly MethodInfo ExecuteProjectedQueryMethodInfo =
        typeof(MongoShapedQueryCompilingExpressionVisitor)
            .GetTypeInfo()
            .DeclaredMethods
            .Single(m => m.Name == nameof(ExecuteProjectedQuery));

    private static readonly MethodInfo CreateInnerSourceMethodInfo =
        typeof(MongoShapedQueryCompilingExpressionVisitor)
            .GetTypeInfo()
            .GetDeclaredMethod(nameof(CreateInnerSourceTyped))!;

    private static Expression CreateInnerSource(
        MongoQueryContext mongoQueryContext,
        BsonSerializerFactory bsonSerializerFactory,
        IReadOnlyEntityType innerEntityType,
        string collectionName,
        MongoTransaction? transaction)
    {
        return (Expression)CreateInnerSourceMethodInfo
            .MakeGenericMethod(innerEntityType.ClrType)
            .Invoke(null, [mongoQueryContext, bsonSerializerFactory, innerEntityType, collectionName, transaction])!;
    }

    private static Expression CreateInnerSourceTyped<TInner>(
        MongoQueryContext mongoQueryContext,
        BsonSerializerFactory bsonSerializerFactory,
        IReadOnlyEntityType innerEntityType,
        string collectionName,
        MongoTransaction? transaction)
    {
        // The driver's Join/GroupJoin translator needs the inner operand to be a bare IMongoQueryable over a collection (a ConstantExpression), so
        // .As(serializer) can't be used as for the outer source. Wrap the collection so its DocumentSerializer returns EF's entity serializer,
        // keeping EF's element-name / discriminator / BsonRepresentation mappings on the inner side.
        var innerCollection = new SerializerOverrideCollection<TInner>(
            mongoQueryContext.MongoClient.GetCollection<TInner>(collectionName),
            (IBsonSerializer<TInner>)bsonSerializerFactory.GetEntitySerializer(innerEntityType));
        var innerQueryable = transaction == null
            ? innerCollection.AsQueryable()
            : innerCollection.AsQueryable(transaction.Session);
        return innerQueryable.Expression;
    }
}
