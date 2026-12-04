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
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
#if !EF8
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
#endif
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Query;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using MongoDB.Driver.Linq;
using MongoDB.EntityFrameworkCore.Diagnostics;
#if !EF8
using MongoDB.EntityFrameworkCore.Extensions;
#endif
using MongoDB.EntityFrameworkCore.Query.Expressions;
using MongoDB.EntityFrameworkCore.Query.Visitors.Dependencies;
using MongoDB.EntityFrameworkCore.Serializers;
using MongoDB.EntityFrameworkCore.Storage;

namespace MongoDB.EntityFrameworkCore.Query.Visitors;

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

        EnsureBulkRootTypeOrThrow(entityType, nonQueryExpression);

        if (nonQueryExpression.Strategy == MongoNonQueryExpression.BulkStrategy.TwoPhase)
        {
            // Two-phase needs the entity's _id key to project phase-1 targets and act by { _id: $in }.
            EnsureBulkKeyOrThrow(entityType, nonQueryExpression);
        }

        // The plan closes over the entity type / serializer factory / non-query expression (all compile-time
        // constants) and is embedded into the compiled query. Its delegates perform the runtime translation;
        // MongoBulkOperationExecutor (Storage) runs the writes, transaction, and diagnostics.
        var plan = (MongoBulkPlan)CreateBulkPlanMethodInfo
            .MakeGenericMethod(entityType.ClrType)
            .Invoke(null, [entityType, _bsonSerializerFactory, nonQueryExpression])!;

        var executor = QueryCompilationContext.IsAsync
            ? MongoBulkExecuteAsyncMethodInfo
            : MongoBulkExecuteMethodInfo;

        return Expression.Call(
            null,
            executor,
            QueryCompilationContext.QueryContextParameter,
            Expression.Constant(plan));
    }

    // Builds the compile-time plan for a bulk operation. Generic over TSource so the deferred translation
    // delegates can close over the correctly-typed serializer/queryable; invoked once via reflection from
    // VisitNonQuery with entityType.ClrType. The translation helpers stay here in the query pipeline; only
    // the resulting FilterDefinition / UpdateDefinition / IQueryable<BsonDocument> cross to the executor.
    private static MongoBulkPlan CreateBulkPlan<TSource>(
        IReadOnlyEntityType entityType,
        BsonSerializerFactory bsonSerializerFactory,
        MongoNonQueryExpression nonQuery)
    {
        var isUpdate = nonQuery.Kind == MongoNonQueryExpression.OperationKind.Update;
        var isTwoPhase = nonQuery.Strategy == MongoNonQueryExpression.BulkStrategy.TwoPhase;

        return new MongoBulkPlan
        {
            Kind = isUpdate ? MongoBulkOperationKind.Update : MongoBulkOperationKind.Delete,
            Strategy = isTwoPhase ? MongoBulkStrategy.TwoPhase : MongoBulkStrategy.SingleCommand,
            CollectionName = nonQuery.SourceQuery.CollectionExpression.CollectionName,
            BuildFilter = isTwoPhase
                ? null
                : qc => TranslateBulkOrThrow(nonQuery, qc, () => BuildFilter<TSource>(qc, entityType, bsonSerializerFactory, nonQuery)),
            BuildUpdate = isUpdate
                ? qc => TranslateBulkOrThrow(nonQuery, qc, () => BuildUpdate<TSource>(qc, entityType, bsonSerializerFactory, nonQuery))
                : null,
            // BuildTargetIdQuery is wrapped for build-time translation failures, exactly like BuildFilter/BuildUpdate
            // above. That alone is not sufficient: the driver's LINQ provider defers translation of some shapes (e.g.
            // a GroupBy subquery inside a Where predicate) past query construction, so the equivalent failure can
            // instead surface only once MongoBulkOperationExecutor enumerates the query. WrapTargetIdTranslationFailure
            // covers that second throw site — see its doc comment on MongoBulkPlan.
            BuildTargetIdQuery = isTwoPhase
                ? qc => TranslateBulkOrThrow(nonQuery, qc, () => BuildIdDocumentQuery<TSource>(qc, entityType, bsonSerializerFactory, nonQuery))
                : null,
            WrapTargetIdTranslationFailure = isTwoPhase
                ? (exception, qc) => BuildBulkTranslationFailure(nonQuery, exception, qc)
                : null,
        };
    }
#endif

    /// <inheritdoc/>
    protected override Expression VisitShapedQuery(ShapedQueryExpression shapedQueryExpression)
    {
        if (shapedQueryExpression.QueryExpression is not MongoQueryExpression mongoQueryExpression)
        {
            throw new NotSupportedException($" Unhandled expression node type '{nameof(shapedQueryExpression.QueryExpression)}'");
        }

        var rootEntityType = mongoQueryExpression.CollectionExpression.EntityType;
        var projectedEntityType = QueryCompilationContext.Model.FindEntityType(
            shapedQueryExpression.ResultCardinality == ResultCardinality.Enumerable
                ? shapedQueryExpression.Type.TryGetItemType()!
                : shapedQueryExpression.Type);

        if (projectedEntityType == null)
        {
            return VisitProjectedQuery(shapedQueryExpression, rootEntityType, mongoQueryExpression);
        }

        // Entity path: full BsonDocuments shaped into tracked/untracked entity instances
        return CompileShapedQuery(shapedQueryExpression, mongoQueryExpression, rootEntityType,
            (bsonDoc, behavior) => new MongoProjectionBindingRemovingExpressionVisitor(
                rootEntityType, mongoQueryExpression, bsonDoc, behavior));
    }

    private MethodCallExpression VisitProjectedQuery(
        ShapedQueryExpression shapedQueryExpression,
        IEntityType rootEntityType,
        MongoQueryExpression mongoQueryExpression)
    {
        VerifyNoClientConstant(shapedQueryExpression.ShaperExpression);

        if (ProjectionAnalyzer.CanPushDown(shapedQueryExpression.ShaperExpression))
        {
            // Push-down path: scalar/anonymous projections handled entirely by LINQ V3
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

        // Mixed path: projection contains entity references that LINQ V3 can't handle.
        // Strip the Select so the driver returns full BsonDocuments keyed by EF-configured
        // element names; the client-side shaper handles the projection. The Select may sit
        // directly on the captured expression, or under a no-arg cardinality terminator
        // (Single/First/etc.) which we also need to rebind to the un-projected source type.
        mongoQueryExpression.CapturedExpression = StripPushedDownSelect(mongoQueryExpression.CapturedExpression);

        return CompileShapedQuery(shapedQueryExpression, mongoQueryExpression, rootEntityType,
            (bsonDoc, behavior) => new MongoMixedProjectionBindingRemovingExpressionVisitor(
                rootEntityType, mongoQueryExpression, bsonDoc, behavior));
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

    private MethodCallExpression CompileShapedQuery(
        ShapedQueryExpression shapedQueryExpression,
        MongoQueryExpression mongoQueryExpression,
        IEntityType rootEntityType,
        Func<ParameterExpression, QueryTrackingBehavior, System.Linq.Expressions.ExpressionVisitor> createBindingRemover)
    {
        var bsonDocParameter = Expression.Parameter(typeof(BsonDocument), "bsonDoc");
        var trackingBehavior = QueryCompilationContext.QueryTrackingBehavior;

        var shaperBody = shapedQueryExpression.ShaperExpression;
        var bsonInjector = new BsonDocumentInjectingExpressionVisitor();
        shaperBody = bsonInjector.Visit(shaperBody);
#if EF8 || EF9
        shaperBody = InjectEntityMaterializers(shaperBody);
#else
        shaperBody = InjectStructuralTypeMaterializers(shaperBody);
#endif
        shaperBody = createBindingRemover(bsonDocParameter, trackingBehavior).Visit(shaperBody);

        // Lift all BsonDocument/BsonArray variables to the lambda level so they are
        // accessible across entity boundaries in join projections.
        if (bsonInjector.AllVariables.Count > 0)
        {
            shaperBody = Expression.Block(
                shaperBody.Type,
                bsonInjector.AllVariables,
                shaperBody);
        }

        var shaperLambda = Expression.Lambda(
            shaperBody,
            QueryCompilationContext.QueryContextParameter,
            bsonDocParameter);
        var compiledShaper = shaperLambda.Compile();

        var projectedType = shaperLambda.ReturnType;
        var standAloneStateManager = QueryCompilationContext.QueryTrackingBehavior ==
                                     QueryTrackingBehavior.NoTrackingWithIdentityResolution;

        return Expression.Call(null,
            ExecuteShapedQueryMethodInfo.MakeGenericMethod(rootEntityType.ClrType, projectedType),
            QueryCompilationContext.QueryContextParameter,
            Expression.Constant(rootEntityType),
            Expression.Constant(_bsonSerializerFactory),
            Expression.Constant(mongoQueryExpression),
            Expression.Constant(compiledShaper),
            Expression.Constant(_contextType),
            Expression.Constant(standAloneStateManager),
            Expression.Constant(_threadSafetyChecksEnabled),
            Expression.Constant(shapedQueryExpression.ResultCardinality));
    }

    private static (MongoQueryContext, MongoExecutableQuery) TranslateQuery<TSource>(
        QueryContext queryContext,
        IReadOnlyEntityType entityType,
        BsonSerializerFactory bsonSerializerFactory,
        MongoQueryExpression queryExpression,
        ResultCardinality resultCardinality,
        Func<MongoEFToLinqTranslatingExpressionVisitor, Expression?, Expression> translate)
    {
        var mongoQueryContext = (MongoQueryContext)queryContext;
        var collection = mongoQueryContext.MongoClient.GetCollection<TSource>(queryExpression.CollectionExpression.CollectionName);

        var transaction = mongoQueryContext.Context.Database.CurrentTransaction as MongoTransaction;
        var queryable = transaction == null ? collection.AsQueryable() : collection.AsQueryable(transaction.Session);
        var source = queryable.As((IBsonSerializer<TSource>)bsonSerializerFactory.GetEntitySerializer(entityType));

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
            new(queryTranslator.AdditionalState));

        return (mongoQueryContext, executableQuery);
    }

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

    private static QueryingEnumerable<BsonDocument, TResult> ExecuteShapedQuery<TSource, TResult>(
        QueryContext queryContext,
        IReadOnlyEntityType entityType,
        BsonSerializerFactory bsonSerializerFactory,
        MongoQueryExpression queryExpression,
        Func<QueryContext, BsonDocument, TResult> shaper,
        Type contextType,
        bool standAloneStateManager,
        bool threadSafetyChecksEnabled,
        ResultCardinality resultCardinality)
    {
        var (mongoQueryContext, executableQuery) = TranslateQuery<TSource>(
            queryContext, entityType, bsonSerializerFactory, queryExpression, resultCardinality,
            (translator, expression) => translator.Translate(expression, resultCardinality));

        return new QueryingEnumerable<BsonDocument, TResult>(
            mongoQueryContext,
            executableQuery,
            shaper,
            contextType,
            standAloneStateManager,
            threadSafetyChecksEnabled,
            GetOnZeroResultsAction(queryExpression));
    }

#if !EF8
    // The bulk filter/update/target-id query is translated from user expressions at execution time. When a
    // predicate or setter shape that slipped past compile-time validation can't be translated (e.g. a GroupBy
    // subquery in the Where), the driver/LINQ layer throws a raw ExpressionNotSupportedException / ArgumentException.
    // Convert those into EF Core's canonical non-query translation failure so callers see a consistent
    // "could not be translated" error. InvalidOperationException is left as-is — it already carries either
    // that canonical message or the provider's cross-DbSet rejection.
    private static T TranslateBulkOrThrow<T>(MongoNonQueryExpression nonQuery, QueryContext queryContext, Func<T> translate)
    {
        try
        {
            return translate();
        }
        catch (Exception exception) when (exception is not InvalidOperationException)
        {
            throw BuildBulkTranslationFailure(nonQuery, exception, queryContext);
        }
    }

    // Shared message construction for the two sites that convert a raw bulk-translation failure into EF's
    // canonical form: TranslateBulkOrThrow above (build-time failures, invoked synchronously from this class)
    // and MongoBulkOperationExecutor's WrapTargetIdTranslationFailure delegate (enumeration-time failures the
    // driver defers past query construction — see MongoBulkPlan.WrapTargetIdTranslationFailure). Both need the
    // identical message, and only this class has nonQuery.SourceQuery.CapturedExpression to build it from, so
    // the executor is handed a closure over this rather than duplicating the message text in Storage.
    //
    // The driver's own exceptions print the failing LINQ expression with its constants and captured values inlined
    // ("... Where(x => x.Ssn == "123-45-6789")"), and an exception message is often logged or shown. Unless sensitive-data
    // logging is on (the switch that governs the bulk Command), the driver's text is kept with its string and numeric
    // literals masked, and the raw exception is not attached.
    private static InvalidOperationException BuildBulkTranslationFailure(
        MongoNonQueryExpression nonQuery, Exception exception, QueryContext queryContext)
    {
        var expression = nonQuery.SourceQuery.CapturedExpression?.Print();
        var fromDriver = exception.GetType().Assembly == typeof(MongoClient).Assembly;
        var sensitive = queryContext is MongoQueryContext { UpdateLogger: var logger } && logger.ShouldLogSensitiveData();
        if (!fromDriver || sensitive)
        {
            return MongoQueryableMethodTranslatingExpressionVisitor.NonQueryTranslationFailed(expression, exception.Message, exception);
        }

        var masked = MaskLiterals(exception.Message);
        return MongoQueryableMethodTranslatingExpressionVisitor.NonQueryTranslationFailed(
            expression, masked, new InvalidOperationException(masked));
    }

    private static readonly Regex StringLiteral = new(@"""(?:[^""\\]|\\.)*""");

    private static readonly Regex NumericLiteral = new(@"(?<![\w.])\d+(?:\.\d+)?(?:[eE][+-]?\d+)?[LlMmFfDdUu]*(?![\w])");

    internal static string MaskLiterals(string message)
        => NumericLiteral.Replace(StringLiteral.Replace(message, "\"?\""), "?");

    // A derived entity type in a TPH hierarchy is mapped to its *root's* collection
    // (MongoEntityTypeExtensions.GetCollectionName walks to the root), but unlike EF's relational visitor,
    // MongoQueryableMethodTranslatingExpressionVisitor.CreateShapedQueryExpression adds no discriminator
    // predicate for the queried type. On the read path that yields the wrong rows; on this path it would
    // *destroy or overwrite* them -- verified empirically before this guard existed: with a context exposing
    // both DbSet<Animal> and DbSet<Cat>, db.Cats.ExecuteDelete() issued deleteMany({}) and removed the Dog too,
    // and db.Cats.ExecuteUpdate(...) renamed all three documents (see
    // FunctionalTests/Query/BulkOperationsInheritanceTests). Reject until a real discriminator filter exists.
    //
    // This does not affect OfType<TDerived>(): TranslateOfType swaps only the shaper's structural type and
    // leaves CollectionExpression.EntityType as the queried root, so entityType.BaseType is null there and the
    // two-phase path continues to carry the discriminator via phase 1's reuse of the read pipeline.
    private static void EnsureBulkRootTypeOrThrow(IReadOnlyEntityType entityType, MongoNonQueryExpression nonQuery)
    {
        if (entityType.BaseType != null)
        {
            throw MongoQueryableMethodTranslatingExpressionVisitor.NonQueryTranslationFailed(
                nonQuery.SourceQuery.CapturedExpression?.Print(),
                $"a bulk delete or update cannot be applied to the derived entity type '{entityType.DisplayName()}'. "
                + $"It shares the collection '{entityType.GetCollectionName()}' with the rest of its hierarchy, and the "
                + "MongoDB provider does not yet add a discriminator filter for a derived-type source, so the operation "
                + "would affect every document in that collection. Query the root type and narrow it instead, for "
                + $"example with 'OfType<{entityType.ClrType.Name}>()'.");
        }
    }

    // Validates that the entity has a primary key mapped to _id (always true for a MongoDB root entity).
    // Keyless entities cannot use two-phase delete and fall back to the canonical non-query failure.
    private static void EnsureBulkKeyOrThrow(IReadOnlyEntityType entityType, MongoNonQueryExpression nonQuery)
    {
        if (entityType.FindPrimaryKey() == null)
        {
            throw MongoQueryableMethodTranslatingExpressionVisitor.NonQueryTranslationFailed(
                nonQuery.SourceQuery.CapturedExpression?.Print(),
                "the entity must have a primary key to use paging ('Skip'/'Take') or an 'OfType' type filter "
                + "in a bulk delete or update.");
        }
    }

    // Builds a driver query that yields the raw stored BsonDocuments for the bulk source, by reusing the
    // read path's TranslateQuery (which applies Where/OrderBy/Skip/Take/Distinct/OfType via the driver and
    // reads the ambient transaction session) and asking the driver provider for BsonDocument results. Reusing
    // the read path here is precisely why OfType's { _t: ... } discriminator filter comes along for free on
    // the two-phase path — see ClassifyBulkSource's doc comment.
    //
    // Phase 1 only ever reads each matched document's _id (MongoBulkOperationExecutor.MaterializeIds), so a
    // { $project: { _id: 1 } } stage is appended to the translated pipeline. What that buys is fewer bytes on
    // the wire and much less client-side BSON parsing -- the server returns one-field documents instead of whole
    // ones, which for a large target set is the bulk of phase 1's cost. It does NOT generally turn the read into
    // a covered index scan: a secondary index entry carries the indexed keys plus an internal RecordId, not the
    // document's _id, so { _id: 1 } is answerable from the index alone only when _id is itself part of that
    // index's key (or the collection is clustered on _id) -- otherwise the server still fetches each candidate
    // document, exactly as before.
    //
    // The stage is appended *last*, after everything the source contributed ($match/$sort/$skip/$limit, and any
    // OfType discriminator $match), so it cannot change which documents phase 1 selects -- in particular it
    // cannot strip the discriminator before that $match applies. Two tests pin the position: the appended-last
    // assertion in BulkOperationsCommandTests.Two_phase_delete_projects_only_the_id_in_phase_one and the wire
    // capture in BulkOperationsInheritanceTests.ExecuteDelete_with_OfType_phase1_query_carries_the_discriminator_filter_on_the_wire.
    private static IQueryable<BsonDocument> BuildIdDocumentQuery<TSource>(
        QueryContext queryContext,
        IReadOnlyEntityType entityType,
        BsonSerializerFactory bsonSerializerFactory,
        MongoNonQueryExpression nonQuery)
    {
        var (_, executableQuery) = TranslateQuery<TSource>(
            queryContext, entityType, bsonSerializerFactory, nonQuery.SourceQuery, ResultCardinality.Enumerable,
            (translator, expression) =>
                translator.Translate(MongoNonQueryExpression.UnwrapBulkOperator(expression)!, ResultCardinality.Enumerable));

        var documents = executableQuery.Provider.CreateQuery<BsonDocument>(executableQuery.Query);

        // A fresh stage document per call: the driver renders a BsonDocumentPipelineStageDefinition by handing
        // back the very BsonDocument instance it was given (AstUniversalStage.Render), which then travels into
        // the rendered pipeline, the aggregate command, and IMongoQueryProvider.LoggedStages -- so a shared
        // static instance would be aliased into every execution's rendered output.
        return documents.AppendStage(
            new BsonDocumentPipelineStageDefinition<BsonDocument, BsonDocument>(
                new BsonDocument("$project", new BsonDocument("_id", 1))));
    }

    /// <summary>
    /// Builds the server-side <see cref="FilterDefinition{BsonDocument}"/> that scopes a bulk operation by combining the
    /// predicates of every <c>Where</c> in the captured chain. Each predicate body is lowered through the EF→driver-LINQ
    /// visitor (rewriting <c>EF.Property</c> to <c>Mql.Field</c>) and rebound to a single shared parameter, then rendered
    /// with the EF entity serializer so element names honor the EF model. An empty chain matches every document.
    /// </summary>
    private static FilterDefinition<BsonDocument> BuildFilter<TSource>(
        QueryContext queryContext,
        IReadOnlyEntityType entityType,
        BsonSerializerFactory bsonSerializerFactory,
        MongoNonQueryExpression nonQuery)
    {
        var sharedParameter = Expression.Parameter(typeof(TSource), "e");
        var translator = new MongoEFToLinqTranslatingExpressionVisitor(
            queryContext, Expression.Constant(null, typeof(IQueryable<TSource>)), bsonSerializerFactory);

        Expression? combinedBody = null;
        var expression = MongoNonQueryExpression.UnwrapBulkOperator(nonQuery.SourceQuery.CapturedExpression);
        // Invariant: ClassifyBulkSource (in the method-translating visitor) admits, for the single-command path,
        // only Where and the operators MongoNonQueryExpression.IsAffectedSetNeutral recognizes as not changing
        // which documents are affected — so this walk should consume the whole chain down to the root, collecting
        // every Where and stepping over the rest. Matched by method definition, exactly as ClassifyBulkSource
        // matches, so the two layers can never disagree about what is admitted here (in particular, an indexed
        // Where must never reach this branch: rebinding only Parameters[0] would leave its index parameter
        // unbound in the predicate lambda built below).
        while (expression is MethodCallExpression { Method: { DeclaringType: var declaringType } method } call
               && declaringType == typeof(Queryable))
        {
            var definition = method.IsGenericMethod ? method.GetGenericMethodDefinition() : method;

            if (definition == QueryableMethods.Where)
            {
                var predicate = call.Arguments[1].UnwrapLambdaFromQuote();
                var translatedBody = translator.Visit(predicate.Body)!;
                translatedBody = ReplacingExpressionVisitor.Replace(
                    predicate.Parameters[0], sharedParameter, translatedBody);
                combinedBody = combinedBody == null
                    ? translatedBody
                    : Expression.AndAlso(combinedBody, translatedBody);
            }
            else if (MongoNonQueryExpression.IsAffectedSetNeutral(definition))
            {
                // Do not affect which documents match; skip over them and keep collecting predicates from
                // further in. Stopping here would silently drop every inner Where.
            }
            else
            {
                throw MongoQueryableMethodTranslatingExpressionVisitor.NonQueryTranslationFailed(
                    nonQuery.SourceQuery.CapturedExpression?.Print(),
                    $"The '{method.Name}' operator cannot scope a single-command bulk operation.");
            }

            expression = call.Arguments[0];
        }

        if (combinedBody == null)
        {
            return FilterDefinition<BsonDocument>.Empty;
        }

        var predicateLambda = Expression.Lambda<Func<TSource, bool>>(combinedBody, sharedParameter);
        var efSerializer = (IBsonSerializer<TSource>)bsonSerializerFactory.GetEntitySerializer(entityType);
        var rendered = new ExpressionFilterDefinition<TSource>(predicateLambda)
            .Render(new RenderArgs<TSource>(efSerializer, BsonSerializer.SerializerRegistry));

        return rendered;
    }

    /// <summary>
    /// Builds the server-side update for a bulk update. When no setter is self-referencing the update is a simple
    /// <c>$set</c> document of serialized literal values. When any setter references the entity being updated the update
    /// becomes an aggregation pipeline containing a single <c>$set</c> stage; self-referencing setters contribute a
    /// rendered aggregation expression and constant setters contribute their serialized value wrapped in <c>$literal</c>
    /// so it is never evaluated as an expression (the two can mix freely).
    /// </summary>
    private static UpdateDefinition<BsonDocument> BuildUpdate<TSource>(
        QueryContext queryContext,
        IReadOnlyEntityType entityType,
        BsonSerializerFactory bsonSerializerFactory,
        MongoNonQueryExpression nonQuery)
    {
        var setters = nonQuery.Setters;

        if (!setters.Any(s => s.IsSelfReferencing))
        {
            var setDoc = new BsonDocument();
            foreach (var setter in setters)
            {
                setDoc[GetSetElementKey(setter.Property)] = SerializeConstant(queryContext, bsonSerializerFactory, setter);
            }

            return new BsonDocumentUpdateDefinition<BsonDocument>(new BsonDocument("$set", setDoc));
        }

        // Pipeline-form update: required as soon as any setter references the document being updated.
        var efSerializer = (IBsonSerializer<TSource>)bsonSerializerFactory.GetEntitySerializer(entityType);
        var entityParameter = Expression.Parameter(typeof(TSource), "e");
        var setStageDoc = new BsonDocument();

        foreach (var setter in setters)
        {
            if (setter.IsSelfReferencing)
            {
                setStageDoc[GetSetElementKey(setter.Property)] = RenderSelfReferencingValue<TSource>(
                    queryContext, bsonSerializerFactory, entityParameter, efSerializer, setter);
            }
            else
            {
                // Inside an aggregation stage a '$'-prefixed string is a field path/variable and a document can be
                // an operator expression, so constant values must be wrapped in $literal to be stored as data.
                setStageDoc[GetSetElementKey(setter.Property)] =
                    new BsonDocument("$literal", SerializeConstant(queryContext, bsonSerializerFactory, setter));
            }
        }

        var setStage = new BsonDocument("$set", setStageDoc);
        var pipeline = PipelineDefinition<BsonDocument, BsonDocument>.Create(new[] { setStage });
        return Builders<BsonDocument>.Update.Pipeline(pipeline);
    }

    /// <summary>
    /// Returns the dotted document path a property is stored at, so a <c>$set</c> key always agrees with where
    /// the serializer reads the value from. Most properties are a single element name, but
    /// <see cref="BsonSerializerFactory.GetPropertySerializationInfo"/> maps some — composite-primary-key parts —
    /// to a path such as <c>_id.OrderID</c>. Using <c>GetElementName()</c> alone would create a new top-level
    /// field instead of updating the stored one.
    /// </summary>
    /// <remarks>
    /// The <c>ElementPath</c> branch is unreachable today: the only property kind
    /// <see cref="BsonSerializerFactory.GetPropertySerializationInfo"/> maps to a path is a composite-primary-key
    /// part, and <c>MongoQueryableMethodTranslatingExpressionVisitor.BuildSetter</c>'s <c>IsPrimaryKey()</c> guard
    /// already rejects every primary-key setter target before a setter can reach here. It is kept deliberately —
    /// as defence-in-depth — so this method stays the single authority on "where does this property live in the
    /// document" and agrees with the serializer even for a property kind that doesn't exist yet. If the primary-key
    /// guard in <c>BuildSetter</c> is ever removed or narrowed, this branch becomes load-bearing again.
    /// </remarks>
    private static string GetSetElementKey(IProperty property)
    {
        var info = BsonSerializerFactory.NonValidating.GetPropertySerializationInfo(property);
        return info.ElementPath is { Count: > 0 } path ? string.Join('.', path) : info.ElementName;
    }

    /// <summary>
    /// Evaluates a constant/parameter setter value to a CLR constant and serializes it to a <see cref="BsonValue"/>
    /// using the same property serializer the write pipeline uses, so enum / Guid / representation handling matches
    /// inserts and SaveChanges updates.
    /// </summary>
    private static BsonValue SerializeConstant(
        QueryContext queryContext, BsonSerializerFactory bsonSerializerFactory, MongoNonQueryExpression.Setter setter)
    {
        var value = EvaluateToConstant(queryContext, setter);
        var serializationInfo = bsonSerializerFactory.GetPropertySerializationInfo(setter.Property);
        return serializationInfo.SerializeValue(value);
    }

    /// <summary>
    /// Renders a self-referencing setter value (e.g. <c>o =&gt; o.Quantity + 1</c>) to an aggregation-expression
    /// <see cref="BsonValue"/>. The value body is lowered through the EF→driver-LINQ visitor, rebound to a single shared
    /// parameter, and rendered with the EF entity serializer so element names honor the EF model.
    /// </summary>
    private static BsonValue RenderSelfReferencingValue<TSource>(
        QueryContext queryContext,
        BsonSerializerFactory bsonSerializerFactory,
        ParameterExpression entityParameter,
        IBsonSerializer<TSource> efSerializer,
        MongoNonQueryExpression.Setter setter)
    {
        var translator = new MongoEFToLinqTranslatingExpressionVisitor(
            queryContext, Expression.Constant(null, typeof(IQueryable<TSource>)), bsonSerializerFactory)
        {
            // The value is written back to the document, so it must stay in the stored representation (EF-337).
            ReadStoredForm = true
        };
        var translatedBody = translator.Visit(setter.ValueExpression)!;

        // The translated body still references the original setter parameter(s); rebind to the shared parameter.
        translatedBody = RebindSetterValueParameters(translatedBody, entityParameter, setter.Property);

        var renderer = GetAggregateRenderer(typeof(TSource), setter.Property.ClrType);
        return (BsonValue)renderer.Invoke(null, [entityParameter, translatedBody, efSerializer])!;
    }

    private static BsonValue RenderAggregateExpression<TSource, TResult>(
        ParameterExpression entityParameter,
        Expression body,
        IBsonSerializer<TSource> efSerializer)
    {
        var lambda = Expression.Lambda<Func<TSource, TResult>>(
            body.Type == typeof(TResult) ? body : Expression.Convert(body, typeof(TResult)),
            entityParameter);
        return new ExpressionAggregateExpressionDefinition<TSource, TResult>(lambda)
            .Render(new RenderArgs<TSource>(efSerializer, BsonSerializer.SerializerRegistry));
    }

    /// <summary>
    /// Evaluates a setter value expression (constant, captured closure, or query parameter) to a CLR value.
    /// Unlike <c>MongoEFToLinqTranslatingExpressionVisitor.TryEvaluateToConstant</c>, this method intentionally
    /// lets compile-and-evaluate failures propagate as exceptions — throwing on an un-evaluatable setter value
    /// is preferable to silently writing null.
    /// </summary>
    private static object? EvaluateToConstant(QueryContext queryContext, MongoNonQueryExpression.Setter setter)
    {
        var expression = setter.ValueExpression;
        while (expression is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked } convert)
        {
            expression = convert.Operand;
        }

        if (expression is ConstantExpression constant)
        {
            return constant.Value;
        }

        // A MemberExpression's Member is always a FieldInfo or a PropertyInfo — Expression.MakeMemberAccess
        // rejects every other MemberInfo kind ("not field or property") — so these two cases are exhaustive and
        // nothing actually falls through to the query-parameter checks or the fallback below.
        if (expression is MemberExpression { Expression: ConstantExpression closureConstant } member)
        {
            switch (member.Member)
            {
                case FieldInfo field:
                    return field.GetValue(closureConstant.Value);
                case PropertyInfo prop:
                    return prop.GetValue(closureConstant.Value);
            }
        }

#if EF8 || EF9
        if (expression is ParameterExpression param
            && param.Name?.StartsWith(QueryCompilationContext.QueryParameterPrefix, StringComparison.Ordinal) == true
            && queryContext.ParameterValues.TryGetValue(param.Name, out var value))
        {
            return value;
        }
#else
        if (expression is Microsoft.EntityFrameworkCore.Query.QueryParameterExpression queryParam)
        {
            return queryContext.Parameters[queryParam.Name];
        }
#endif

        // Compile-and-evaluate fallback, reached when the value is neither a literal, a captured-closure member nor
        // an already-extracted query parameter — for instance a value lambda containing a call EF's
        // EvaluatableExpressionFilter refuses to pre-evaluate (Guid.NewGuid, DateTime.UtcNow, Random.Next). The
        // delegate is cached on the setter, whose owning MongoNonQueryExpression is baked into the compiled query
        // as a constant; without the cache a lambda is rebuilt and compiled on every execution of an
        // already-compiled query.
        //
        // Caching the delegate — as opposed to the value it returns — is what makes this safe, and makes it safe
        // unconditionally. Compile() is a pure function of an immutable expression tree, and the code it emits
        // reads external state at *invoke* time rather than folding it in: a field or property of an object baked
        // in as a ConstantExpression, a static, or the result of a method call is re-read on every call. So
        // invoking the cached delegate on execution N returns exactly what building and invoking a fresh delegate
        // on execution N would have. No "this fallback is only reached for parameter-independent expressions"
        // invariant is needed — which matters, because that is not true: a value lambda such as
        // `o => capturedPrefix + Guid.NewGuid()` reaches here with an extracted query parameter still embedded in
        // it. Such a tree cannot be compiled at all: Compile() throws over the unbound parameter, on EF9 as an
        // InvalidOperationException ("variable '...' of type '...' referenced from scope '...', but it is not
        // defined"). That one is *not* canonicalized -- TranslateBulkOrThrow's filter deliberately excludes
        // InvalidOperationException, on the assumption that an InvalidOperationException reaching it already
        // carries EF's canonical message or the provider's cross-DbSet rejection, which this one does not. So it
        // escapes raw, with the runtime's wording rather than "could not be translated". That is a diagnostics
        // gap, not a correctness one, and it is not what this cache is about; what matters here is that the slot
        // is only populated once Compile() has returned, so a shape that throws goes on throwing identically
        // rather than being masked by a cached delegate.
        //
        // Concurrency: EF's compiled-query cache is shared across DbContext instances, so this slot is reachable
        // from more than one thread even though a single DbContext is not thread-safe. The race is benign — by the
        // argument above any two delegates built here are interchangeable, and the reference assignment is atomic —
        // so at worst a delegate is built twice and one is discarded. Two details keep that true: the slot is read
        // once into a local, so a concurrent write cannot be observed as two different values within one call; and
        // the slot is volatile, so a reader cannot see the reference published ahead of the delegate's own
        // initialization on a weakly-ordered architecture.
        var compiled = setter.CompiledValue;
        if (compiled == null)
        {
            compiled = Expression.Lambda<Func<object?>>(Expression.Convert(expression, typeof(object))).Compile();
            setter.CompiledValue = compiled;
        }

        return compiled();
    }

    /// <summary>
    /// Rebinds the <see cref="ParameterExpression"/> in a translated self-referencing setter body to the shared
    /// entity parameter, so the assembled value lambda has exactly one parameter as required by the renderer.
    /// Rebinding is by type rather than identity because translation through
    /// <see cref="MongoEFToLinqTranslatingExpressionVisitor"/> discards the original parameter identity — which is
    /// only sound while there is exactly one parameter of the entity type. More than one is rejected rather than
    /// silently merged, because merging renders a wrong update with no error. <paramref name="property"/> is the
    /// setter target, threaded through only so the exception below can name which <c>SetProperty</c> call is at
    /// fault.
    /// </summary>
    internal static Expression RebindSetterValueParameters(Expression body, ParameterExpression target, IProperty property)
    {
        var collector = new EntityParameterCollector(target.Type);
        collector.Visit(body);

        if (collector.Parameters.Count > 1)
        {
            throw new InvalidOperationException(
                $"The self-referencing bulk update setter for '{property.DeclaringType.DisplayName()}.{property.Name}' "
                + $"referenced more than one '{target.Type.Name}' parameter, which the MongoDB provider cannot render "
                + "as a single aggregation expression; compute the value first and pass it as a constant/parameter, "
                + "or perform the update via the change tracker instead.");
        }

        return new ParameterRebindingExpressionVisitor(target).Visit(body)!;
    }

    private sealed class EntityParameterCollector(Type entityType) : System.Linq.Expressions.ExpressionVisitor
    {
        public HashSet<ParameterExpression> Parameters { get; } = [];

        protected override Expression VisitParameter(ParameterExpression node)
        {
            if (node.Type == entityType)
            {
                Parameters.Add(node);
            }

            return base.VisitParameter(node);
        }
    }

    private sealed class ParameterRebindingExpressionVisitor(ParameterExpression target)
        : System.Linq.Expressions.ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node)
            => node.Type == target.Type ? target : base.VisitParameter(node);
    }

    private static readonly MethodInfo CreateBulkPlanMethodInfo =
        typeof(MongoShapedQueryCompilingExpressionVisitor)
            .GetTypeInfo()
            .DeclaredMethods
            .Single(m => m.Name == nameof(CreateBulkPlan));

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

    private static readonly MethodInfo RenderAggregateExpressionMethodInfo =
        typeof(MongoShapedQueryCompilingExpressionVisitor)
            .GetTypeInfo()
            .DeclaredMethods
            .Single(m => m.Name == nameof(RenderAggregateExpression));

    /// <summary>
    /// Constructed <see cref="RenderAggregateExpression{TSource,TResult}"/> methods, keyed by their two type
    /// arguments. The construction depends on nothing else, so it does not have to be repeated for every
    /// self-referencing setter on every execution; the reflective <c>Invoke</c> itself still happens per setter per
    /// execution, since that is what actually renders the value. Keys are bounded by the model's entity types and
    /// settable property types.
    /// </summary>
    private static readonly ConcurrentDictionary<(Type Source, Type Result), MethodInfo> RenderAggregateExpressionCache
        = new();

    private static MethodInfo GetAggregateRenderer(Type sourceType, Type resultType)
        => RenderAggregateExpressionCache.GetOrAdd(
            (sourceType, resultType),
            static key => RenderAggregateExpressionMethodInfo.MakeGenericMethod(key.Source, key.Result));
#endif

    private static readonly MethodInfo ExecuteShapedQueryMethodInfo =
        typeof(MongoShapedQueryCompilingExpressionVisitor)
            .GetTypeInfo()
            .DeclaredMethods
            .Single(m => m.Name == nameof(ExecuteShapedQuery));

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
        // The driver's Join/GroupJoin pipeline translator requires the inner operand to be a bare
        // IMongoQueryable backed by a collection (a ConstantExpression). It rejects an operand wrapped
        // in .As(serializer) (a MethodCallExpression), so we cannot use .As(...) here as we do for the
        // outer source. Instead we wrap the collection so its DocumentSerializer returns EF's entity
        // serializer; the driver derives the inner pipeline-input serializer from collection.DocumentSerializer,
        // which keeps EF's element-name / discriminator / BsonRepresentation mappings on the inner side.
        var innerCollection = new SerializerOverrideCollection<TInner>(
            mongoQueryContext.MongoClient.GetCollection<TInner>(collectionName),
            (IBsonSerializer<TInner>)bsonSerializerFactory.GetEntitySerializer(innerEntityType));
        var innerQueryable = transaction == null
            ? innerCollection.AsQueryable()
            : innerCollection.AsQueryable(transaction.Session);
        return innerQueryable.Expression;
    }
}
