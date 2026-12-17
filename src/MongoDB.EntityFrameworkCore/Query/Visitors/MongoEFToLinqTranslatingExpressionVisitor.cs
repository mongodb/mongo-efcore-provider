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
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Query;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Serializers;
using MongoDB.Driver;
using MongoDB.Driver.Linq;
using MongoDB.EntityFrameworkCore.Diagnostics;
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.Metadata;
using MongoDB.EntityFrameworkCore.Query.Expressions;
using MongoDB.EntityFrameworkCore.Query.NativeTranslation.Stages;
using MongoDB.EntityFrameworkCore.Serializers;

namespace MongoDB.EntityFrameworkCore.Query.Visitors;

/// <summary>
/// Visits the tree resolving any query context parameter bindings and EF references so the query can be used with the MongoDB V3 LINQ provider.
/// </summary>
internal sealed partial class MongoEFToLinqTranslatingExpressionVisitor : System.Linq.Expressions.ExpressionVisitor
{
    // Operands of ==, != and Equals that are read in their stored form: equality of the stored value is exact, and
    // keeps working where converting it would not (the driver cannot render decimal.MinValue/MaxValue constants).
    private readonly HashSet<Expression> _storedFormOperands = new(ReferenceEqualityComparer.Instance);

    private static readonly MethodInfo MqlFieldMethodInfo = GetMqlFieldMethodDefinition();

    private static MethodInfo GetMqlFieldMethodDefinition()
        => ((MethodCallExpression)((Expression<Func<object, string, IBsonSerializer<object>, object>>)
            ((document, fieldName, serializer) => Mql.Field(document, fieldName, serializer))).Body)
            .Method.GetGenericMethodDefinition();

    /// <summary>
    /// <c>Mql.Field&lt;TSource, TField&gt;(source, elementName, serializer)</c>: reads <paramref name="elementName"/> off
    /// <paramref name="source"/> as <paramref name="fieldType"/> with <paramref name="serializer"/>.
    /// </summary>
    private static MethodCallExpression MqlField(
        Expression source, Type fieldType, string? elementName, IBsonSerializer serializer)
        => Expression.Call(
            null,
            MqlFieldMethodInfo.MakeGenericMethod(source.Type, fieldType),
            source,
            Expression.Constant(elementName),
            Expression.Constant(serializer));

    // DateTimeOffset members whose translation is rewritten below to work around the driver not
    // implementing IBsonDocumentSerializer on DateTimeOffsetSerializer (CSHARP-5296 / EF-218).
    private static readonly HashSet<string> DateTimeOffsetComponentMembers =
    [
        nameof(DateTimeOffset.DateTime),
        nameof(DateTimeOffset.LocalDateTime), // Recognised only so that it can be rejected explicitly.
        nameof(DateTimeOffset.UtcDateTime),
        nameof(DateTimeOffset.Date),
        nameof(DateTimeOffset.TimeOfDay),
        nameof(DateTimeOffset.Year),
        nameof(DateTimeOffset.Month),
        nameof(DateTimeOffset.Day),
        nameof(DateTimeOffset.Hour),
        nameof(DateTimeOffset.Minute),
        nameof(DateTimeOffset.Second),
        nameof(DateTimeOffset.Millisecond),
        nameof(DateTimeOffset.DayOfWeek),
        nameof(DateTimeOffset.DayOfYear)
    ];

    private static readonly MethodInfo DateTimeAddMinutesMethodInfo =
        typeof(DateTime).GetMethod(nameof(DateTime.AddMinutes), [typeof(double)])!;

    private readonly QueryContext _queryContext;
    private readonly Expression _source;
    private readonly BsonSerializerFactory _bsonSerializerFactory;
    private readonly IReadOnlyList<LookupExpression> _pendingLookups;
    private readonly Dictionary<IEntityType, Expression> _innerSources;
    private EntityQueryRootExpression? _foundEntityQueryRootExpression;

    // Cleared when StripJoinForLookup did not actually remove the Join: the driver then renders it natively, and emitting the forceUnwind
    // $lookup/$unwind stages on top is redundant and (for scalar terminals) invalid. Defaults true.
    private bool _appendForceUnwindLookups = true;

    // Lookups this execution emits below the pipeline tail because StripJoinForLookup reattached operators above them that read their
    // output fields. Held per execution, not written onto the shared compile-time LookupExpressions. See IsInjectedEarly.
    private readonly HashSet<LookupExpression> _injectedEarlyLookups = [];

    // Set by StripJoinForLookup when it reattached a bare Inner leaf Select (`Select(ti => ti.Inner)`) that is still the query's element (an
    // operator EF doesn't hoist, e.g. Distinct, sits above it). The driver wraps it as `{ _v: ... }` but the entity shaper reads
    // `_lookup_<Nav>`, so Translate re-presents it there.
    private string? _bareInnerJoinLeafAlias;

    // Where each group is emitted, keyed by reference on the node it goes immediately above. One-shot: Visit removes the entry before
    // recursing. An operator interleaved between two joins gets one entry per boundary (Skip/Take lands between their $lookups).
    private readonly Dictionary<Expression, List<LookupExpression>> _injectAboveNodeLookups =
        new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// Verifies every node in <see cref="_injectAboveNodeLookups"/> was reached during the walk. Should be
    /// unreachable, but otherwise the lookups (also excluded from <c>AppendLookupStages</c>) would vanish and
    /// the query would silently return unjoined rows.
    /// </summary>
    private void AssertAllEarlyLookupInjectionsFired()
    {
        if (_injectAboveNodeLookups.Count > 0)
        {
            throw new InvalidOperationException(
                "A join node recorded for early $lookup injection was never reached while "
                + "translating the query. This is an internal error in the MongoDB EF Core provider; "
                + "please report it with the query that produced it.");
        }
    }

    internal MongoEFToLinqTranslatingExpressionVisitor(
        QueryContext queryContext,
        Expression source,
        BsonSerializerFactory bsonSerializerFactory,
        IReadOnlyList<LookupExpression>? pendingLookups = null,
        Dictionary<IEntityType, Expression>? innerSources = null)
    {
        _queryContext = queryContext;
        _source = source;
        _bsonSerializerFactory = bsonSerializerFactory;
        _pendingLookups = pendingLookups ?? Array.Empty<LookupExpression>();
        _innerSources = innerSources ?? new Dictionary<IEntityType, Expression>();

        // This bridge peels a join to a flat $lookup + $unwind and drops the join's inner source, and with it any filter on it (M22). A lookup
        // with an InnerPredicate can only be honored by the native renderer, so refuse rather than return unfiltered rows. Reached from
        // explicit DriverLinq and from a Native-mode fallback after a late native decline.
        if (_pendingLookups.FirstOrDefault(l => l.IsJoinWithNativeOnlyInnerFilter) is { } filteredJoinLookup)
        {
            throw new NativeTranslation.NativeTranslationNotSupportedException(
                $"The join onto '{filteredJoinLookup.TargetEntityType.DisplayName()}' filters its inner side, which the "
                + "driver-LINQ translation would silently drop, returning unfiltered rows. Only the native translator "
                + "honors it; use MongoQueryProvider.Native or NativeOnly, or filter after the join.");
        }

        // The sort, skip or limit of an element stage belongs to a projected list or first element (`c.Orders.OrderBy(..).ToList()`), which
        // EmitLookupStages renders natively and copies to the leaf's alias. Stages with no leaf behind them have nothing that reads the array,
        // so the list would come back empty or unfiltered.
        if (_pendingLookups.FirstOrDefault(l => l.HasElementStagesWithoutLeaf) is { } nativeOnlyArray)
        {
            throw new NativeTranslation.NativeTranslationNotSupportedException(
                $"The projected collection of '{nativeOnlyArray.TargetEntityType.DisplayName()}' entities is only supported by the "
                + "native translator; the driver-LINQ translation would return an empty or unfiltered list. "
                + "Use MongoQueryProvider.Native or NativeOnly.");
        }

        // An element leaf's array is copied to the member's projection alias in the whole document the shaper reads; an alias that is also a
        // stored field of the root would overwrite what another leaf (or the whole entity) reads from it.
        if (_pendingLookups.Any(l => l.ElementLeafAliases.Count > 0)
            && source.Type.TryGetItemType() is { } rootClrType
            && FindEntityType(rootClrType) is { } rootEntityType)
        {
            var storedNames = rootEntityType.GetProperties().Select(p => p.GetElementName())
                .Concat(rootEntityType.GetNavigations().Where(n => n.IsEmbedded()).Select(n => n.TargetEntityType.GetContainingElementName()))
                .ToHashSet();

            foreach (var lookup in _pendingLookups)
            {
                foreach (var alias in lookup.ElementLeafAliases)
                {
                    if (alias.Contains('.') || storedNames.Contains(alias))
                    {
                        throw new NativeTranslation.NativeTranslationNotSupportedException(
                            $"The projected collection '{alias}' has the same name as a stored field of '{rootEntityType.DisplayName()}', "
                            + "which the driver-LINQ translation would overwrite. Rename the projection member, or use MongoQueryProvider.Native or NativeOnly.");
                    }
                }
            }
        }
    }

    private int _predicateDepth;

    private static readonly MethodInfo IsNullOrMissingMethod =
        typeof(Mql).GetMethod(nameof(Mql.IsNullOrMissing))!;

    private static readonly HashSet<string> PredicateMethodNames =
    [
        nameof(Queryable.Where), nameof(Queryable.Any), nameof(Queryable.All), nameof(Queryable.Count),
        nameof(Queryable.LongCount), nameof(Queryable.First), nameof(Queryable.FirstOrDefault),
        nameof(Queryable.Single), nameof(Queryable.SingleOrDefault), nameof(Queryable.Last),
        nameof(Queryable.LastOrDefault), nameof(Queryable.SkipWhile), nameof(Queryable.TakeWhile)
    ];

    public Dictionary<string, object> AdditionalState { get; } = new();

    /// <summary>
    /// When <see langword="true"/>, properties are always read in their stored form (never through <c>$convert</c>).
    /// Used for values written back by a bulk update, which must stay in the stored representation (EF-337).
    /// </summary>
    internal bool ReadStoredForm { get; init; }

    /// <summary>
    /// Translate a projected query (anonymous types with entity members).
    /// Strips joins for lookup-based queries and appends any pending $lookup stages.
    /// </summary>
    public Expression TranslateProjected(Expression? efQueryExpression)
    {
        if (efQueryExpression != null)
            StageBridgeOwnedLookups(efQueryExpression);

        GuardAgainstMultiBranchNavigationCount(efQueryExpression);

        if (efQueryExpression == null)
        {
            return AppendLookupStages(_source);
        }

        // Explicit Join with pending lookups: strip the join and use $lookup; otherwise rewrite an Include-generated LeftJoin into
        // Queryable.Join + LeftJoinResult (the driver has no LeftJoin translator). No GuardAgainstUnstrippableForceUnwindJoin here: it would
        // break a correct fallback (e.g. a nested-aggregate GroupBy ReattachComposedOperator can't rebuild). A mixed projection's shaper does
        // have a pre-built shape (UsesDriverJoinFields): a known, unguarded gap.
        Expression expressionToTranslate;
        if (_pendingLookups.Count > 0)
        {
            var stripped = StripJoinForLookup(efQueryExpression);
            GuardAgainstUnstrippableMultiJoin(stripped, efQueryExpression, isEntityShaped: false);
            expressionToTranslate = stripped ?? efQueryExpression;
            // See AppendLookupStages' forceUnwind rule: skip them when the strip did not fire (the driver renders the Join natively).
            _appendForceUnwindLookups = stripped != null;
        }
        else
        {
            expressionToTranslate = RewriteLeftJoins(efQueryExpression, convertExplicitJoins: false);
        }

        SetStoredOrderingQueryRoots(efQueryExpression, expressionToTranslate);
        var query = Visit(expressionToTranslate)!;
        AssertAllEarlyLookupInjectionsFired();
        return AppendLookupStages(query);
    }

    /// <param name="efQueryExpression">The captured EF method chain to rewrite as driver-LINQ.</param>
    /// <param name="resultCardinality">The query's result cardinality.</param>
    /// <param name="guardUnstrippableForceUnwindJoin">
    /// Whether to apply <see cref="GuardAgainstUnstrippableForceUnwindJoin"/>; <see langword="false"/> for the bulk id-document path, which has
    /// no shaper to mismatch (and skips <see cref="RepresentBareInnerJoinLeaf"/>).
    /// </param>
    public MethodCallExpression Translate(
        Expression? efQueryExpression,
        ResultCardinality resultCardinality,
        bool guardUnstrippableForceUnwindJoin = true)
    {
        if (efQueryExpression != null)
            StageBridgeOwnedLookups(efQueryExpression);

        GuardAgainstMultiBranchNavigationCount(efQueryExpression);

        if (efQueryExpression == null) // No LINQ methods, e.g. Direct ToList() against DbSet
        {
            var source = AppendLookupStages(_source);
            return ApplyAsSerializer(source, BsonDocumentSerializer.Instance, typeof(BsonDocument));
        }

        // Explicit Join with pending forceUnwind lookups: strip the join, AppendLookupStages replaces it. Include
        // LeftJoin: strip the outer Select and let the driver handle the LeftJoin natively.
        var expressionToTranslate = efQueryExpression;
        if (_pendingLookups.Any(l => l.ForceUnwind))
        {
            var stripped = StripJoinForLookup(efQueryExpression);
            if (guardUnstrippableForceUnwindJoin)
            {
                GuardAgainstUnstrippableForceUnwindJoin(stripped, efQueryExpression);
            }
            expressionToTranslate = stripped ?? efQueryExpression;
            _appendForceUnwindLookups = stripped != null;
        }
        else if (_innerSources.Count > 0)
        {
            expressionToTranslate = StripOuterSelectForJoin(efQueryExpression) ?? efQueryExpression;
        }

        SetStoredOrderingQueryRoots(efQueryExpression, expressionToTranslate);
        var query = (MethodCallExpression)Visit(expressionToTranslate)!;
        AssertAllEarlyLookupInjectionsFired();

        if (resultCardinality == ResultCardinality.Enumerable)
        {
            var withLookups = RepresentBareInnerJoinLeaf(AppendLookupStages(query), guardUnstrippableForceUnwindJoin);
            return ApplyAsSerializer(withLookups, BsonDocumentSerializer.Instance, typeof(BsonDocument));
        }

        var withLookupsSingle = RepresentBareInnerJoinLeaf(
            AppendLookupStages(query.Arguments[0]), guardUnstrippableForceUnwindJoin);
        var documentQueryableSource = ApplyAsSerializer(withLookupsSingle, BsonDocumentSerializer.Instance, typeof(BsonDocument));

        return Expression.Call(
            null,
            query.Method.GetGenericMethodDefinition().MakeGenericMethod(typeof(BsonDocument)),
            documentQueryableSource);
    }

    /// <summary>
    /// Moves the driver's <c>_v</c>-wrapped bare Inner leaf value back under the <c>_lookup_&lt;Nav&gt;</c> field the
    /// entity shaper reads (see <see cref="_bareInnerJoinLeafAlias"/>). A missing value (a left join's unmatched
    /// row) stays missing and shapes as <see langword="null"/>. Skipped for the bulk id-document path
    /// (<paramref name="hasEntityShaper"/> <see langword="false"/>), which reads no entity.
    /// </summary>
    private Expression RepresentBareInnerJoinLeaf(Expression query, bool hasEntityShaper)
        => hasEntityShaper && _bareInnerJoinLeafAlias is { } alias
            ? AppendBsonStage(query, new BsonDocument("$project", new BsonDocument { { alias, "$_v" }, { "_id", 0 } }))
            : query;

    private static MethodCallExpression ApplyAsSerializer(
        Expression query,
        IBsonSerializer resultSerializer,
        Type resultType)
    {
        var asMethodInfo = AsMethodInfo.MakeGenericMethod(query.Type.GenericTypeArguments[0], resultType);
        var serializerExpression = Expression.Constant(resultSerializer, resultSerializer.GetType());

        return Expression.Call(
            null,
            asMethodInfo,
            query,
            serializerExpression
        );
    }

    private static bool IsAsQueryableMethod(MethodInfo method)
        => method.Name == "AsQueryable" && method.DeclaringType == typeof(Queryable);

    public override Expression? Visit(Expression? expression)
    {
        // Emit the join-replacing $lookup/$unwind stages directly above the recorded node, so operators composed below the joins run first and
        // reattached operators above see the flattened lookup fields. See _injectAboveNodeLookups.
        if (expression != null && _injectAboveNodeLookups.Remove(expression, out var lookupsHere))
        {
            var translatedNode = Visit(expression)!;
            return EmitLookupStages(translatedNode, lookupsHere);
        }

        switch (expression)
        {
            case MaterializeCollectionNavigationExpression materializeCollectionNavigationExpression:
                var subQuery = Visit(materializeCollectionNavigationExpression.Subquery);
                if (subQuery is MethodCallExpression mce && IsAsQueryableMethod(mce.Method))
                {
                    return Visit(mce.Arguments[0]);
                }

                return subQuery;

#if EF8 || EF9
            case ParameterExpression parameterExpression:
                if (parameterExpression.Name?.StartsWith(QueryCompilationContext.QueryParameterPrefix, StringComparison.Ordinal)
                    == true)
                {
                    if (_queryContext.ParameterValues.TryGetValue(parameterExpression.Name, out var value))
                    {
                        return Expression.Constant(value).ConvertIfRequired(expression.Type);
                    }
                }

                break;
#else
            case QueryParameterExpression queryParameterExpression:
                return Expression.Constant(_queryContext.Parameters[queryParameterExpression.Name]).ConvertIfRequired(expression.Type);
#endif

            // Wrap OfType<T> with As(serializer) to re-attach the custom serializer in LINQ3
            case MethodCallExpression
                {
                    Method.Name: nameof(Queryable.OfType), Method.IsGenericMethod: true, Arguments.Count: 1
                } ofTypeCall
                when ofTypeCall.Method.DeclaringType == typeof(Queryable):
                var resultType = ofTypeCall.Method.GetGenericArguments()[0];
                var resultEntityType = _queryContext.Context.Model.FindEntityType(resultType)
                                       ?? throw new NotSupportedException($"OfType type '{resultType.ShortDisplayName()
                                       }' does not map to an entity type.");
                var resultSerializer = _bsonSerializerFactory.GetEntitySerializer(resultEntityType);
                var translatedOfTypeCall = Expression.Call(null, ofTypeCall.Method, Visit(ofTypeCall.Arguments[0])!);
                return ApplyAsSerializer(translatedOfTypeCall, resultSerializer, resultType);

            case MethodCallExpression { Method.Name: nameof(object.Equals), Object: not null, Arguments.Count: 1 } instanceEqualsCall:
                _storedFormOperands.Add(instanceEqualsCall.Object!.RemoveConvert());
                _storedFormOperands.Add(instanceEqualsCall.Arguments[0].RemoveObjectConvert().RemoveConvert());
                var instanceRewrite = TryRewriteEntityEquality(
                    instanceEqualsCall.Object!,
                    instanceEqualsCall.Arguments[0],
                    ExpressionType.Equal);
                if (instanceRewrite != null)
                    return instanceRewrite;

                // Plain C# returns false here (e.g. ((int?)1).Equals((ulong)2)); the driver's Equals translator
                // would instead serialize the RHS with the LHS's serializer and throw. Fold to false.
                if (ExpressionExtensionMethods.IsAlwaysFalseAcrossTypeMismatch(instanceEqualsCall.Object!, instanceEqualsCall.Arguments[0]))
                    return Expression.Constant(false);

                break;

            case MethodCallExpression { Method.Name: nameof(object.Equals), Object: null, Arguments.Count: 2 } methodCallExpression:
                _storedFormOperands.Add(methodCallExpression.Arguments[0].RemoveObjectConvert().RemoveConvert());
                _storedFormOperands.Add(methodCallExpression.Arguments[1].RemoveObjectConvert().RemoveConvert());
                var entityRewrite = TryRewriteEntityEquality(
                    methodCallExpression.Arguments[0].RemoveObjectConvert(),
                    methodCallExpression.Arguments[1].RemoveObjectConvert(),
                    ExpressionType.Equal);
                if (entityRewrite != null)
                    return entityRewrite;

                var left = Visit(methodCallExpression.Arguments[0].RemoveObjectConvert())!;
                var right = Visit(methodCallExpression.Arguments[1].RemoveObjectConvert())!;
                var method = methodCallExpression.Method;

                if (left.Type == right.Type)
                {
                    return Expression.Equal(left.RemoveObjectConvert(), right.RemoveObjectConvert());
                }

                if (ExpressionExtensionMethods.AreMismatchedExactEqualityTypes(
                        Nullable.GetUnderlyingType(left.Type) ?? left.Type,
                        Nullable.GetUnderlyingType(right.Type) ?? right.Type))
                    return Expression.Constant(false);

                var parameters = method.GetParameters();
                left = left.ConvertIfRequired(parameters[0].ParameterType);
                right = right.ConvertIfRequired(parameters[1].ParameterType);
                return Expression.Call(null, method, left, right);

            case MethodCallExpression methodCallExpression
                when methodCallExpression.Method.IsEFPropertyMethod()
                     && methodCallExpression.Arguments[1] is ConstantExpression propertyNameExpression:
                var source = Visit(methodCallExpression.Arguments[0])
                             ?? throw new InvalidOperationException("Unsupported source to EF.Property expression.");

                var propertyName = propertyNameExpression.GetConstantValue<string>();
                var entityType = _queryContext.Context.Model.FindEntityType(source.Type);
                if (entityType != null)
                {
                    var efProperty = entityType.FindProperty(propertyName);
                    if (efProperty != null)
                    {
                        var doc = source;

                        var isCompositeKeyAccess = efProperty.IsPrimaryKey() && entityType.FindPrimaryKey()?.Properties.Count > 1;
                        if (isCompositeKeyAccess)
                        {
                            doc = MqlField(source, typeof(BsonValue), "_id", BsonValueSerializer.Instance);
                        }

                        if (!ReadStoredForm && StoredValueConversion.RequiresConversion(efProperty)
                            && !_storedFormOperands.Contains(methodCallExpression))
                        {
                            return StoredValueConversion.CreateConvertedField(efProperty, doc, MqlFieldMethodInfo)
                                .ConvertIfRequired(methodCallExpression.Method.ReturnType);
                        }

                        var callExpression = MqlField(doc, efProperty.ClrType, efProperty.GetElementName(),
                            BsonSerializerFactory.CreateTypeSerializer(efProperty));
                        return callExpression.ConvertIfRequired(methodCallExpression.Method.ReturnType);
                    }

                    var efNavigation = entityType.FindNavigation(propertyName);
                    if (efNavigation != null)
                    {
                        var callExpression = MqlField(source, efNavigation.ClrType,
                            efNavigation.TargetEntityType.GetContainingElementName(),
                            _bsonSerializerFactory.GetNavigationSerializer(efNavigation));
                        return callExpression.ConvertIfRequired(methodCallExpression.Method.ReturnType);
                    }
                }

                // Kept for backwards compatibility with edge cases.
                var clrProperty = source.Type.GetProperties().FirstOrDefault(p => p.Name == propertyName);
                if (clrProperty != null)
                {
                    var propertyExpression = Expression.Property(source, clrProperty);
                    return propertyExpression.ConvertIfRequired(methodCallExpression.Method.ReturnType);
                }

                var defaultSerializer = BsonSerializer.LookupSerializer(methodCallExpression.Type);
                if (defaultSerializer != null)
                {
                    var callExpression = MqlField(source, methodCallExpression.Type, propertyName, defaultSerializer);
                    return callExpression.ConvertIfRequired(methodCallExpression.Method.ReturnType);
                }

                return VisitMethodCall(methodCallExpression);

            // A numeric property stored as a string is read through $convert so that the server compares, sorts and
            // aggregates the number, not the string (EF-337). Composite-key components go via the _id document below.
            case MemberExpression { Expression: { } convertedSource } convertedMember
                when _queryContext.Context.Model.FindEntityType(convertedSource.Type)?.FindProperty(convertedMember.Member.Name)
                         is { } convertedProperty
                     && !ReadStoredForm
                     && StoredValueConversion.RequiresConversion(convertedProperty)
                     && !_storedFormOperands.Contains(convertedMember)
                     && !(convertedProperty.IsPrimaryKey() && convertedProperty.DeclaringType is IEntityType convertedEntity
                         && convertedEntity.FindPrimaryKey()?.Properties.Count > 1):
                return StoredValueConversion.CreateConvertedField(
                    convertedProperty, Visit(convertedSource)!, MqlFieldMethodInfo).ConvertIfRequired(convertedMember.Type);

            // A JOIN result selector's verbatim entity member access (`(c, o) => new { c.ContactName, o.OrderID }`) becomes Mql.Field reads honoring BSON
            // element names: the driver synthesizes the _outer/_inner result serializer without EF's entity serializers, so `o.OrderID` would resolve
            // to a literal "OrderID" field instead of "_id". Gated on _innerSources so single-collection queries are unaffected.
            case MemberExpression memberExpression
                when _innerSources.Count > 0
                     && memberExpression.Expression != null
                     && _queryContext.Context.Model.FindEntityType(memberExpression.Expression.Type) is { } memberEntityType
                     && (memberEntityType.FindProperty(memberExpression.Member.Name) != null
                         || memberEntityType.FindNavigation(memberExpression.Member.Name) != null):
                {
                    var memberSource = Visit(memberExpression.Expression)
                                       ?? throw new InvalidOperationException("Unsupported source to member access expression.");

                    var memberProperty = memberEntityType.FindProperty(memberExpression.Member.Name);
                    if (memberProperty != null)
                    {
                        var doc = memberSource;

                        var isCompositeKeyAccess = memberProperty.IsPrimaryKey()
                                                   && memberEntityType.FindPrimaryKey()?.Properties.Count > 1;
                        if (isCompositeKeyAccess)
                        {
                            doc = MqlField(memberSource, typeof(BsonValue), "_id", BsonValueSerializer.Instance);
                        }

                        var callExpression = MqlField(doc, memberProperty.ClrType, memberProperty.GetElementName(),
                            BsonSerializerFactory.CreateTypeSerializer(memberProperty));
                        return callExpression.ConvertIfRequired(memberExpression.Type);
                    }

                    var memberNavigation = memberEntityType.FindNavigation(memberExpression.Member.Name)!;
                    var navCall = MqlField(memberSource, memberNavigation.ClrType,
                        memberNavigation.TargetEntityType.GetContainingElementName(),
                        _bsonSerializerFactory.GetNavigationSerializer(memberNavigation));
                    return navCall.ConvertIfRequired(memberExpression.Type);
                }

            // Rebuild DateTimeOffset.DateTime/.Year/.Date/etc from the UTC and Offset fields so the driver's DateTime translator works (CSHARP-5296).
            case MemberExpression { Expression: { } dateTimeOffsetSource } dateTimeOffsetMember
                when dateTimeOffsetSource.Type == typeof(DateTimeOffset)
                     && DateTimeOffsetComponentMembers.Contains(dateTimeOffsetMember.Member.Name):

                if (TryResolveDateTimeOffsetElementAccess(dateTimeOffsetSource, out var dtoDocSource, out var dtoElementName))
                {
                    // .NET evaluates LocalDateTime in the executing machine's time zone, which server-side
                    // aggregation cannot know, so there is no faithful translation. Fail rather than return
                    // a value that silently differs from .NET.
                    if (dateTimeOffsetMember.Member.Name == nameof(DateTimeOffset.LocalDateTime))
                    {
                        throw new NotSupportedException(
                            "DateTimeOffset.LocalDateTime cannot be translated to a server-side query because it depends "
                            + "on the time zone of the machine executing the query. Use '.DateTime' (stored offset) or "
                            + "'.UtcDateTime' instead, or evaluate on the client.");
                    }

                    var dtoDoc = MqlField(dtoDocSource, typeof(BsonValue), dtoElementName, BsonValueSerializer.Instance);
                    var utcField = MqlField(dtoDoc, typeof(DateTime), "DateTime", DateTimeSerializer.Instance);

                    if (dateTimeOffsetMember.Member.Name == nameof(DateTimeOffset.UtcDateTime))
                    {
                        return utcField;
                    }

                    var offsetField = MqlField(dtoDoc, typeof(int), "Offset", Int32Serializer.Instance);

                    var localDateTime = Expression.Call(utcField, DateTimeAddMinutesMethodInfo,
                        Expression.Convert(offsetField, typeof(double)));

                    // The "DateTime" sub-field is millisecond-truncated, and the reconstructed Kind is always Utc —
                    // don't call .ToLocalTime() on it.
                    return dateTimeOffsetMember.Member.Name is nameof(DateTimeOffset.DateTime)
                        ? localDateTime
                        : Expression.MakeMemberAccess(localDateTime, typeof(DateTime).GetProperty(dateTimeOffsetMember.Member.Name)!);
                }

                break;

            case MethodCallExpression methodCallExpression
                when methodCallExpression.IsVectorSearch():
                return ProcessVectorSearch(methodCallExpression);

            case MethodCallExpression methodCallExpression:
                return VisitMethodCall(methodCallExpression);

            case IncludeExpression includeExpression:
                return Visit(includeExpression.EntityExpression);

            case EntityQueryRootExpression entityQueryRootExpression:
                if (_foundEntityQueryRootExpression == null)
                {
                    _foundEntityQueryRootExpression = entityQueryRootExpression;
                    return InjectAfterRootLookupStages(_source);
                }

                if (_innerSources.TryGetValue(entityQueryRootExpression.EntityType, out var innerSource))
                {
                    return innerSource;
                }

                if (_foundEntityQueryRootExpression.EntityType == entityQueryRootExpression.EntityType)
                {
                    return _source;
                }

                throw new InvalidOperationException($"Unsupported cross-DbSet query between '{_foundEntityQueryRootExpression.EntityType.Name}' " +
                                                    $"and '{entityQueryRootExpression.EntityType.Name}'. " +
                                                    "The MongoDB EF Core Provider does not support this cross-collection query. " +
                                                    "Consider using Join, Include, or restructuring your query.");
        }

        return base.Visit(expression);

        Expression ProcessVectorSearch(MethodCallExpression methodCallExpression)
        {
            var propertyExpression = methodCallExpression.Arguments[1].UnwrapLambdaFromQuote();
            var preFilterExpression = methodCallExpression.Arguments[2] is UnaryExpression
                ? methodCallExpression.Arguments[2].UnwrapLambdaFromQuote()
                : null;
            var queryVector = ParamValue<QueryVector>(3);
            var limit = ParamValue<int>(4);
            var options = ParamValue<VectorQueryOptions?>(5);

            var entityType = _queryContext.Context.Model.FindEntityType(_source.Type.TryGetItemType()!);

            // Resolve is reflection-free so its exceptions surface unwrapped, identical to the native path.
            // See VectorSearchStageBuilder.
            var resolved = VectorSearchStageBuilder.Resolve(
                entityType, _source.Type, propertyExpression, options, _queryContext.QueryLogger);

            AdditionalState[MongoExecutableQuery.VectorQueryProperty] = resolved.Member;
            AdditionalState[MongoExecutableQuery.VectorQueryIndexName] = resolved.Options.IndexName!;

            object? filterDefinition = null;
            if (preFilterExpression != null)
            {
                filterDefinition = Activator.CreateInstance(
                    typeof(ExpressionFilterDefinition<>).MakeGenericType(entityType!.ClrType),
                    Visit(preFilterExpression));
            }

            var vectorSearchPipelineStage = VectorSearchStageBuilder.CreateStage(
                entityType!, propertyExpression, resolved, filterDefinition, queryVector!, limit);

            var appendStageMethod = typeof(MongoQueryable).GetMethod(nameof(MongoQueryable.AppendStage))!
                .MakeGenericMethod(entityType!.ClrType, entityType.ClrType);

            var serializerType = typeof(IBsonSerializer<>).MakeGenericType(entityType.ClrType);

            var vectorSource = Expression.Call(
                null,
                appendStageMethod,
                Visit(methodCallExpression.Arguments[0])!,
                Expression.Constant(vectorSearchPipelineStage),
                Expression.Constant(null, serializerType));

            return AppendRawStage(vectorSource, entityType.ClrType, AddScoreField);

#if EF8 || EF9
            TValue? ParamValue<TValue>(int index)
                => (TValue?)_queryContext.ParameterValues[((ParameterExpression)methodCallExpression.Arguments[index]).Name!];
#else
            TValue? ParamValue<TValue>(int index)
                => (TValue?)_queryContext.Parameters[((QueryParameterExpression)methodCallExpression.Arguments[index]).Name];
#endif
        }
    }

    /// <summary>
    /// Resolves a DateTimeOffset-typed sub-expression down to the document and stored element name it
    /// reads from. Returns false for shapes it doesn't recognize, so the caller falls back to default
    /// translation (and the original driver error).
    /// </summary>
    private bool TryResolveDateTimeOffsetElementAccess(Expression expression, [NotNullWhen(true)] out Expression? doc, [NotNullWhen(true)] out string? elementName)
    {
        doc = null;
        elementName = null;

        if (expression is MemberExpression { Member.Name: "Value" } valueMember
            && Nullable.GetUnderlyingType(valueMember.Expression!.Type) == typeof(DateTimeOffset))
        {
            expression = valueMember.Expression!;
        }

        Expression source;
        string propertyName;
        switch (expression)
        {
            case MethodCallExpression methodCall
                when methodCall.Method.IsEFPropertyMethod()
                     && methodCall.Arguments[1] is ConstantExpression { Value: string name }:
                source = methodCall.Arguments[0];
                propertyName = name;
                break;

            case MemberExpression { Expression: { } memberSource } memberExpression:
                source = memberSource;
                propertyName = memberExpression.Member.Name;
                break;

            default:
                return false;
        }

        var entityType = _queryContext.Context.Model.FindEntityType(source.Type);
        var property = entityType?.FindProperty(propertyName);
        if (property == null)
        {
            return false;
        }

        if (property.FindTypeMapping() is { Converter: not null })
        {
            throw new NotSupportedException(
                $"Projecting a member of '{property.DeclaringType.DisplayName()}.{property.Name}' is not supported "
                + "because the property has a value converter configured. Member access on DateTimeOffset "
                + "(e.g. '.DateTime', '.Year') is only supported for the default document representation.");
        }

        if (property.GetBsonRepresentation() is { BsonType: not BsonType.Document } representation)
        {
            throw new NotSupportedException(
                $"Projecting a member of '{property.DeclaringType.DisplayName()}.{property.Name}' is not supported "
                + $"because the property uses a non-default BSON representation ('{representation.BsonType}'). "
                + "Member access on DateTimeOffset (e.g. '.DateTime', '.Year') is only supported for the default "
                + "document representation.");
        }

        doc = Visit(source)!;

        // Composite keys are stored inside the _id document, so go via it as EF.Property access does.
        if (property.IsPrimaryKey() && entityType!.FindPrimaryKey()?.Properties.Count > 1)
        {
            var mqlFieldDoc = MqlFieldMethodInfo.MakeGenericMethod(doc.Type, typeof(BsonValue));
            doc = Expression.Call(null, mqlFieldDoc, doc, Expression.Constant("_id"),
                Expression.Constant(BsonValueSerializer.Instance));
        }

        elementName = property.GetElementName();
        return true;
    }

    private static readonly MethodInfo EFPropertyMethodInfo =
        typeof(EF).GetMethod(nameof(EF.Property))!;

    // Uses the shared constant, not a literal: MongoSelectLowerer requires this stage to be byte-identical to
    // the one MongoPipelineFactory renders for the native path.
    private static readonly BsonDocument AddScoreField =
        new("$addFields",
            new BsonDocument
            {
                { MongoVectorSearchScoreStage.ScoreField, new BsonDocument("$meta", "vectorSearchScore") }
            });

    protected override Expression VisitMember(MemberExpression node)
    {
        ThrowIfComputedFromStoredValue(node);

        // A server-side date part (Hour, Date, Year, ...) of a Local-kind DateTime property is extracted from the stored
        // UTC instant, but the entity materializes as local time, so the value would silently disagree (EF-459).
        if (IsServerDatePart(node, out var receiver))
        {
            ThrowIfLocalKindDateTime(receiver, node.Member.Name);
        }

        return base.VisitMember(node);
    }

    protected override Expression VisitUnary(UnaryExpression node)
    {
        ThrowIfComputedFromStoredValue(node);
        return base.VisitUnary(node);
    }

    protected override Expression VisitConditional(ConditionalExpression node)
    {
        ThrowIfComputedFromStoredValue(node);
        return base.VisitConditional(node);
    }

    // A DateTime member (Hour, Date, Year, ...) the server computes from the stored instant; Kind is not stored.
    private static bool IsServerDatePart(MemberExpression node, [NotNullWhen(true)] out Expression? receiver)
    {
        receiver = node.Expression;
        return receiver != null
               && node.Member.DeclaringType == typeof(DateTime)
               && node.Member.Name != nameof(DateTime.Kind);
    }

    // Calendar arithmetic (AddYears/AddMonths/AddDays): unlike hour-and-smaller adds, it depends on the time zone.
    private static bool IsCalendarAdd(MethodCallExpression node, [NotNullWhen(true)] out Expression? receiver)
    {
        receiver = node.Object;
        return receiver != null
               && node.Method.DeclaringType == typeof(DateTime)
               && node.Method.Name is nameof(DateTime.AddYears) or nameof(DateTime.AddMonths) or nameof(DateTime.AddDays);
    }

    // Throws when `expression` is, or is computed from, a DateTime property configured HasDateTimeKind(Local). The
    // property test is NativeTranslation.NativeDateTimeKindReadBack.IsKindSensitive, shared with the native translator's decline.
    private void ThrowIfLocalKindDateTime(Expression expression, string operation)
    {
        if (FindLocalKindProperty(expression) is { } property)
        {
            throw new InvalidOperationException(
                $"'{operation}' over the Local-kind DateTime property '{property.DeclaringType.DisplayName()}.{property.Name}' "
                + "cannot be translated to a MongoDB query: the server evaluates it in UTC, so the result would differ from "
                + "the local time the property materializes as. Server-side date arithmetic on a property configured with "
                + "HasDateTimeKind(DateTimeKind.Local) is not supported; use a Utc-kind property or evaluate the date part "
                + "on the client, for example after AsEnumerable().");
        }
    }

    // The pass-through node set (casts, .Date, AddXxx, ??, ?:) mirrors the native translator's walker over the
    // MongoExpression tree, NativeTranslation.NativeDateTimeKindReadBack.ReferencesKindSensitiveProperty; change the two
    // together.
    private IProperty? FindLocalKindProperty(Expression? expression)
    {
        switch (expression)
        {
            case UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked or ExpressionType.TypeAs } convert:
                return FindLocalKindProperty(convert.Operand);

            case MemberExpression { Expression: { } inner, Member.Name: "Value" or nameof(DateTime.Date) }
                when Nullable.GetUnderlyingType(inner.Type) == typeof(DateTime) || inner.Type == typeof(DateTime):
                return FindLocalKindProperty(inner);

            case MethodCallExpression { Object: { } target } call
                when call.Method.DeclaringType == typeof(DateTime) && call.Method.Name.StartsWith("Add", StringComparison.Ordinal):
                return FindLocalKindProperty(target);

            case BinaryExpression { NodeType: ExpressionType.Coalesce } coalesce:
                return FindLocalKindProperty(coalesce.Left) ?? FindLocalKindProperty(coalesce.Right);

            case ConditionalExpression conditional:
                return FindLocalKindProperty(conditional.IfTrue) ?? FindLocalKindProperty(conditional.IfFalse);

            case MethodCallExpression { Method: var method, Arguments: [{ } source, ConstantExpression { Value: string name }, ..] }
                when method.IsEFPropertyMethod():
                return FindLocalKindProperty(source.Type, name);

            case MemberExpression { Expression: { } owner, Member: PropertyInfo propertyInfo }:
                return FindLocalKindProperty(owner.Type, propertyInfo.Name);

            default:
                return null;
        }
    }

    private IProperty? FindLocalKindProperty(Type entityClrType, string propertyName)
    {
        foreach (var entityType in _queryContext.Context.Model.FindEntityTypes(entityClrType))
        {
            if (entityType.FindProperty(propertyName) is { } property && NativeTranslation.NativeDateTimeKindReadBack.IsKindSensitive(property))
                return property;
        }

        return null;
    }

    protected override Expression VisitMethodCall(MethodCallExpression node)
    {
        // Join keys match on the stored form: equality of stored values is exact, and the driver cannot render a
        // $convert as a join key field (EF-337).
        if (node.Method.DeclaringType == typeof(Queryable)
            && node.Method.Name is nameof(Queryable.Join) or nameof(Queryable.GroupJoin) or "LeftJoin" or "RightJoin"
            && node.Arguments.Count == 5)
        {
            MarkJoinKeyOperands(node.Arguments[2].UnwrapLambdaFromQuote().Body);
            MarkJoinKeyOperands(node.Arguments[3].UnwrapLambdaFromQuote().Body);
        }

        // The driver's partial evaluator folds a call with no query-source operands (Random.Next, Guid.NewGuid) into a
        // single constant, giving every row the same value. Refuse rather than return silently wrong rows.
        NonDeterministicCalls.ThrowIfNonDeterministic(node);

        // A sort key or aggregate over a property whose stored form orders differently (EF-337); see the StoredOrdering
        // partial.
        ThrowIfOrderingOrAggregateOverStoredOrdering(node);
        ThrowIfComputedFromStoredValue(node);

        // Calendar arithmetic (day/month/year) over a Local-kind DateTime property is evaluated by the server in UTC.
        if (IsCalendarAdd(node, out var addReceiver))
        {
            ThrowIfLocalKindDateTime(addReceiver, node.Method.Name);
        }

        // The driver renders a DateTimeOffset as its stored {DateTime, Ticks, Offset} sub-document, so ToString would
        // silently yield BSON JSON (EF-217). A top-level projected call is evaluated client-side before reaching
        // here (MongoProjectionBindingExpressionVisitor); anything else cannot be translated, so fail loudly.
        if (MongoProjectionBindingExpressionVisitor.IsDateTimeOffsetToString(node))
        {
            throw new InvalidOperationException(
                "DateTimeOffset.ToString() cannot be translated to a MongoDB query: the server has no equivalent of the .NET "
                + "formatting. Project the DateTimeOffset and call ToString() on the client, for example after AsEnumerable().");
        }

        ThrowIfDateTimeOffsetConcatenation(node);

        ThrowIfLocalKindGroupKeyDateOperation(node);

        // The driver renders g.Key inside a $group accumulator as the input document's _id; see the GroupingKey partial.
        node = RewriteGroupingKeyReferencesInElementLambdas(node);

        if (node.Method.Name == nameof(Enumerable.Contains))
        {
            // list.Contains(e.Price) is an equality test on the stored form too.
            _storedFormOperands.Add((node.Object is not null && node.Arguments.Count == 1
                ? node.Arguments[0]
                : node.Arguments[^1]).RemoveObjectConvert().RemoveConvert());
            var rewrite = VisitContainsMethod(node);
            if (rewrite != null)
                return rewrite;
        }

        // A projected/filtered cross-collection navigation Count (EF lowers it to
        // Queryable.Count(Queryable.Where(DbSet<Target>(), fkPredicate))): rewrite to Enumerable.Count over
        // Mql.Field(outerDoc, "_lookup_<Nav>", navSerializer), which the driver renders as a server-side $size.
        if (TryRewriteCollectionNavigationCount(node, out var sizeRewrite))
        {
            return sizeRewrite;
        }

        // The other terminal operators (and a predicated Count) over the same correlation: Sum, Min, Max, Average, Any, All, Count(pred).
        if (TryRewriteReferencedCollectionOperator(node, out var referencedOperatorRewrite))
        {
            return referencedOperatorRewrite;
        }

        var zeroTakeRewrite = TryRewriteZeroTake(node);
        if (zeroTakeRewrite != null)
        {
            return zeroTakeRewrite;
        }

        // Bare embedded-collection Count (`b.Posts.Count`); see TryRewriteEmbeddedCollectionNavigationCount.
        if (TryRewriteEmbeddedCollectionNavigationCount(node, out var embeddedCountRewrite))
        {
            return embeddedCountRewrite;
        }

        if (node.Method.DeclaringType == typeof(Queryable) || node.Method.DeclaringType == typeof(Enumerable))
        {
            if (PredicateMethodNames.Contains(node.Method.Name) && node.Arguments.Count > 1)
            {
                // The lambda arguments of these methods are predicates, where the "" a null string operand
                // produces cannot surface as data (see TryRewriteNullPropagatingStringCall).
                var source = Visit(node.Arguments[0])!;
                _predicateDepth++;
                try
                {
                    return node.Update(null, [source, .. node.Arguments.Skip(1).Select(a => Visit(a)!)]);
                }
                finally
                {
                    _predicateDepth--;
                }
            }
        }

        var endsWithRewrite = TryRewriteEndsWith(node);
        if (endsWithRewrite != null)
        {
            return endsWithRewrite;
        }

        var nullSafeStringRewrite = TryRewriteNullPropagatingStringCall(node);
        if (nullSafeStringRewrite != null)
        {
            return nullSafeStringRewrite;
        }

        return base.VisitMethodCall(node);
    }

    private void MarkJoinKeyOperands(Expression key)
    {
        key = key.RemoveConvert();
        _storedFormOperands.Add(key);
        if (key is NewExpression newExpression)
        {
            foreach (var argument in newExpression.Arguments)
                MarkJoinKeyOperands(argument);
        }
    }

    /// <summary>
    /// Rewrites <c>s.ToUpper()</c>, <c>s.ToLower()</c> and <c>s.Substring(...)</c> (and chains of them) into
    /// <c>Mql.IsNullOrMissing(s) ? null : s.F(...)</c> (EF-469). MongoDB's <c>$toUpper</c>, <c>$toLower</c> and
    /// <c>$substrCP</c> return <c>""</c> for a null <i>or missing</i> operand rather than null, which silently
    /// turns a null column into an empty string in projections, grouping keys and aggregates. A chain such as
    /// <c>s.ToUpper().Substring(0, 2)</c> is guarded once on its root, since each call propagates null.
    /// Predicate lambdas (<c>Where</c>, <c>Any</c>, ...) are not rewritten: the "" cannot surface as data there,
    /// and rewriting would defeat the index-friendly forms the driver renders for e.g. <c>ToUpper() == "X"</c>.
    /// The other string operators the provider translates already propagate null.
    /// </summary>
    private Expression? TryRewriteNullPropagatingStringCall(MethodCallExpression node)
    {
        if (_predicateDepth > 0 || !IsNullBlindStringCall(node))
        {
            return null;
        }

        var call = BuildUnguardedChain(node, out var root);
        if (root is ConstantExpression { Value: not null })
        {
            return call;
        }

        var isNullOrMissing = Expression.Call(IsNullOrMissingMethod.MakeGenericMethod(typeof(string)), root);
        return Expression.Condition(
            isNullOrMissing,
            Expression.Constant(null, typeof(string)),
            call);
    }

    private static readonly MethodInfo RegexIsMatchWithOptionsMethod =
        typeof(Regex).GetMethod(nameof(Regex.IsMatch), [typeof(string), typeof(string), typeof(RegexOptions)])!;

    /// <summary>
    /// Rewrites <c>s.EndsWith(term)</c> (and the <c>char</c> and Ordinal/OrdinalIgnoreCase overloads) with a constant
    /// or parameterized term into <c>Regex.IsMatch(s, "&lt;escaped term&gt;\z")</c>. The driver renders
    /// <c>EndsWith</c> as a regex anchored with <c>$</c>, which also matches just before a trailing <c>\n</c> (so
    /// <c>"a.pdf\n"</c> ends with <c>".pdf"</c>) and rejects a NUL in the term, and it has no
    /// <c>OrdinalIgnoreCase</c> form in a bulk filter. The pattern is built by
    /// <see cref="NativeTranslation.MongoRegexPatternBuilder"/>, as for the native translation, so both paths agree. A term that is
    /// another field, or null, is left to the driver.
    /// </summary>
    private Expression? TryRewriteEndsWith(MethodCallExpression node)
    {
        if (node.Object is null
            || node.Method.DeclaringType != typeof(string)
            || node.Method.Name != nameof(string.EndsWith)
            || node.Arguments.Count is < 1 or > 2)
        {
            return null;
        }

        var ignoreCase = false;
        if (node.Arguments.Count == 2)
        {
            if (node.Arguments[1].Type != typeof(StringComparison)
                || TryEvaluateToConstant(node.Arguments[1]) is not StringComparison comparison
                || comparison is not (StringComparison.Ordinal or StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            ignoreCase = comparison == StringComparison.OrdinalIgnoreCase;
        }

        var term = TryEvaluateToConstant(node.Arguments[0]) switch
        {
            string text => text,
            char character => character.ToString(),
            _ => null
        };

        if (term is null)
        {
            return null;
        }

        return Expression.Call(
            RegexIsMatchWithOptionsMethod,
            Visit(node.Object)!,
            Expression.Constant(NativeTranslation.MongoRegexPatternBuilder.BuildPattern(term, MongoRegexKind.EndsWith)),
            Expression.Constant(ignoreCase ? RegexOptions.IgnoreCase : RegexOptions.None));
    }

    private Expression BuildUnguardedChain(MethodCallExpression node, out Expression root)
    {
        Expression target;
        if (node.Object is MethodCallExpression inner && IsNullBlindStringCall(inner))
        {
            target = BuildUnguardedChain(inner, out root);
        }
        else
        {
            root = target = Visit(node.Object)!;
        }

        return Expression.Call(target, node.Method, node.Arguments.Select(a => Visit(a)!));
    }

    private static bool IsNullBlindStringCall(MethodCallExpression node)
        => node.Object != null
           && node.Method.DeclaringType == typeof(string)
           && node.Method.Name is nameof(string.ToUpper) or nameof(string.ToLower)
               or nameof(string.ToUpperInvariant) or nameof(string.ToLowerInvariant) or nameof(string.Substring);

    /// <summary>
    /// Rewrites <c>source.Take(0)</c> (constant or parameterized) into <c>source.Where(_ => false)</c>, since
    /// the driver rejects <c>$limit: 0</c>. Parameters are already resolved to constants by this point.
    /// </summary>
    private Expression? TryRewriteZeroTake(MethodCallExpression node)
    {
        if (node.Method.Name != nameof(Queryable.Take)
            || node.Method.DeclaringType != typeof(Queryable)
            || node.Arguments.Count != 2
            || TryEvaluateToConstant(node.Arguments[1]) is not 0)
        {
            return null;
        }

        var elementType = node.Method.GetGenericArguments()[0];
        var parameter = Expression.Parameter(elementType, "_");
        var falsePredicate = Expression.Lambda(Expression.Constant(false), parameter);

        return Visit(Expression.Call(
            null,
            QueryableMethods.Where.MakeGenericMethod(elementType),
            node.Arguments[0],
            Expression.Quote(falsePredicate)));
    }

    private static bool IsQueryableOrEnumerable(MethodInfo method)
        => method.DeclaringType == typeof(Queryable) || method.DeclaringType == typeof(Enumerable);

    private static bool IsBareQueryableCount(MethodCallExpression node)
        => node.Method.DeclaringType == typeof(Queryable)
           && node.Arguments.Count == 1
           && node.Method.Name is nameof(Queryable.Count) or nameof(Queryable.LongCount);

    private static MethodInfo GetEnumerableCountMethod(MethodCallExpression countCall, Type elementType)
        => (countCall.Method.Name == nameof(Queryable.LongCount)
                ? EnumerableMethods.LongCountWithoutPredicate
                : EnumerableMethods.CountWithoutPredicate)
            .MakeGenericMethod(elementType);

    /// <summary>
    /// Rewrites a bare embedded (owned) collection-navigation <c>Count</c>/<c>LongCount</c> (e.g.
    /// <c>b.Posts.Count</c>) into <c>Enumerable.Count</c> over a <c>??</c>-normalized array read, because the
    /// driver renders a bare Count as <c>$size</c>, which throws on a missing or null array.
    /// </summary>
    private bool TryRewriteEmbeddedCollectionNavigationCount(MethodCallExpression node, [NotNullWhen(true)] out Expression? result)
    {
        result = null;

        if (!IsBareQueryableCount(node))
        {
            return false;
        }

        if (node.Arguments[0] is not MethodCallExpression
            {
                Method: { Name: nameof(Queryable.AsQueryable), DeclaringType: var asQueryableDeclaring }
            } asQueryableCall
            || asQueryableDeclaring != typeof(Queryable))
        {
            return false;
        }

        // Embedded collection navigations only: AsQueryable(...) also wraps non-field sources (e.g. an
        // IGrouping), which rewriting would miscompile.
        if (asQueryableCall.Arguments[0] is not MethodCallExpression efPropertyCall
            || !efPropertyCall.Method.IsEFPropertyMethod()
            || efPropertyCall.Arguments[1] is not ConstantExpression { Value: string propertyName }
            || _queryContext.Context.Model.FindEntityType(efPropertyCall.Arguments[0].Type) is not { } sourceEntityType
            || sourceEntityType.FindNavigation(propertyName) is not { } navigation
            || !navigation.IsEmbedded())
        {
            return false;
        }

        var fieldAccess = Visit(asQueryableCall.Arguments[0]);
        var elementType = fieldAccess?.Type.TryGetItemType();
        if (elementType == null)
        {
            return false;
        }

        var countMethod = GetEnumerableCountMethod(node, elementType);

        var emptyCollection = Expression.Constant(CreateEmptyCollection(fieldAccess!.Type, elementType), fieldAccess.Type);
        var normalizedFieldAccess = Expression.Coalesce(fieldAccess, emptyCollection);

        result = Expression.Call(null, countMethod, normalizedFieldAccess);
        return true;
    }

    // Interface-typed (IList<T>, ICollection<T>, IEnumerable<T>, ...) collection properties can't be
    // built by Activator.CreateInstance; an empty T[] is assignable to all of them.
    private static object CreateEmptyCollection(Type collectionType, Type elementType)
        => collectionType.IsInterface
            ? Array.CreateInstance(elementType, 0)
            : Activator.CreateInstance(collectionType)!;

    /// <summary>
    /// Rewrites <c>Queryable.Count(Queryable.Where(DbSet&lt;Target&gt;(), fkPredicate))</c> (and the
    /// <c>LongCount</c> variant) — the lowered form of a projected/filtered collection-navigation count
    /// such as <c>c.Orders.Count</c> — into <c>Enumerable.Count(Mql.Field(outerDoc, "_lookup_&lt;Nav&gt;",
    /// navSerializer))</c>. The collection array is materialized by the matching <see
    /// cref="LookupExpression.InjectAfterRoot"/> $lookup; the driver renders the count as a server-side
    /// <c>{ $size: "$_lookup_&lt;Nav&gt;" }</c>.
    ///
    /// Guard: only fires when there is exactly one <see cref="LookupExpression.InjectAfterRoot"/> lookup
    /// pending. Multiple such lookups arise under a set operation (e.g. Union of two nav-count branches)
    /// where only one branch's root $lookup is injected; rewriting then would produce a runtime
    /// "$size must be an array" error, so we leave the subtree untranslated (translation failure) instead.
    /// </summary>
    private static readonly HashSet<string> SetOperationMethodNames =
        new(StringComparer.Ordinal) { "Union", "Concat", "Except", "Intersect" };

    /// <summary>
    /// Defence in depth for the whole-entity path (<see cref="Translate"/>; not the bulk path, not
    /// <see cref="TranslateProjected"/>). With a <c>ForceUnwind</c> lookup pending, the shaper is pre-built
    /// (<see cref="Expressions.MongoQueryExpression.UsesDriverJoinFields"/>) for the flat
    /// <c>_lookup_&lt;Nav&gt;</c> shape whether or not <see cref="StripJoinForLookup"/> succeeds. If a strip
    /// fails, this throws <see cref="InvalidOperationException"/> rather than letting the shaper hit a confusing
    /// BSON-materialization error.
    /// </summary>
    private void GuardAgainstUnstrippableForceUnwindJoin(Expression? stripped, Expression efQueryExpression)
    {
        if (stripped == null && _pendingLookups.Any(l => l.ForceUnwind))
        {
            throw new InvalidOperationException(
                Microsoft.EntityFrameworkCore.Diagnostics.CoreStrings.TranslationFailed(efQueryExpression.Print()));
        }
    }

    /// <summary>
    /// A projected collection-navigation count is materialized by a single <c>$lookup</c> injected right
    /// after the root source. Under a set operation (e.g. <c>Union</c>) where more than one branch reads
    /// the looked-up collection, the non-leading branch becomes a <c>$unionWith</c> sub-pipeline that does
    /// not see that root-level <c>$lookup</c>, so its server-side <c>{ $size: "$_lookup_&lt;Nav&gt;" }</c>
    /// would fail at runtime with "argument to $size must be an array". Detect that shape and fail
    /// translation cleanly (an <see cref="InvalidOperationException"/>) instead of emitting a pipeline that
    /// crashes on the server.
    /// </summary>
    private void GuardAgainstMultiBranchNavigationCount(Expression? efQueryExpression)
    {
        if (efQueryExpression == null
            || !(_pendingLookups.Any(l => l.InjectAfterRoot || l.IsBridgeReadableArray) || _bridgeOwnedLookups.Count > 0))
        {
            return;
        }

        var finder = new MultiBranchNavigationCountFinder();
        finder.Visit(efQueryExpression);
        if (finder.HasMultiBranchNavigationCount)
        {
            throw new InvalidOperationException(
                Microsoft.EntityFrameworkCore.Diagnostics.CoreStrings.TranslationFailed(efQueryExpression.Print()));
        }
    }

    /// <summary>
    /// When <see cref="StripJoinForLookup"/> declines a shape (returns <see langword="null"/>), the Join
    /// chain survives in the translated tree and the driver renders it natively as nested
    /// <c>_outer</c>/<c>_inner</c> documents - see the call sites' comments.
    /// <para>
    /// An ENTITY-shaped result (<paramref name="isEntityShaped"/>, i.e. reached via <see cref="Translate"/>
    /// rather than <see cref="TranslateProjected"/>) materializes via an alias keyed off
    /// <see cref="Expressions.MongoQueryExpression.UsesDriverJoinFields"/> — a flat <c>_lookup_&lt;Alias&gt;</c>
    /// field when 2+ forced-unwind lookups are registered, or the driver-native <c>_inner</c> field for a
    /// single reference join. The native fallback here produces neither: it's the UNMODIFIED nested
    /// <c>_outer</c>/<c>_inner</c> shape, valid for only ONE level of driver-native nesting. With 2+
    /// registered lookups declined, that mismatch is unconditionally wrong regardless of join kind - reject
    /// it always, not only when a join happens to be left-outer.
    /// </para>
    /// <para>
    /// A scalar/anonymous projection (<c>!isEntityShaped</c>) never reads through that alias — its leaf
    /// fields are baked in as literal structural paths (e.g. <c>Outer.Outer._id</c>) that match whatever
    /// shape the driver's native rendering actually produces, so chaining native rendering two levels deep
    /// is fine there as long as every join involved is a plain inner <c>Join</c> (see
    /// <c>NorthwindMiscellaneousQueryMongoTest.Join_Customers_Orders_Orders_Skip_Take_Same_Properties</c>).
    /// It still breaks when one of the un-reattached joins is left-outer (<c>LeftJoin</c>/<c>GroupJoin</c> +
    /// <c>DefaultIfEmpty</c>) - the second level's null-preserving <c>$unwind</c> re-nests under another
    /// <c>_outer</c> that those baked-in paths never expected, materializing null entities instead of
    /// failing loudly (see EF-X024).
    /// </para>
    /// </summary>
    private void GuardAgainstUnstrippableMultiJoin(Expression? stripped, Expression fullQuery, bool isEntityShaped)
    {
        var forceUnwindLookups = _pendingLookups.Where(l => l.ForceUnwind).ToList();
        if (stripped == null
            && forceUnwindLookups.Count > 1
            && (isEntityShaped || forceUnwindLookups.Any(l => l.PreserveNullAndEmptyArrays)))
        {
            throw new InvalidOperationException(
                Microsoft.EntityFrameworkCore.Diagnostics.CoreStrings.TranslationFailed(fullQuery.Print()));
        }
    }

    /// <summary>
    /// Detects a set operation (Union/Concat/Except/Intersect) at least two of whose operands contain a
    /// projected collection-navigation count subtree (<c>Count(Where(EntityQueryRootExpression, fk))</c>).
    /// </summary>
    private sealed class MultiBranchNavigationCountFinder : System.Linq.Expressions.ExpressionVisitor
    {
        public bool HasMultiBranchNavigationCount { get; private set; }

        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            if (SetOperationMethodNames.Contains(node.Method.Name)
                && IsQueryableOrEnumerable(node.Method))
            {
                var branchesWithCount = node.Arguments.Count(ContainsNavigationCount);
                if (branchesWithCount >= 2)
                {
                    HasMultiBranchNavigationCount = true;
                }

                // Any other terminal over a referenced collection (Sum, Any, Count(pred), ...) reads a root-level array a `$unionWith`
                // sub-pipeline cannot see, which the server rejects at run time; fail at translation instead, as it always did.
                if (node.Arguments.Any(ContainsOtherReferencedTerminal))
                {
                    HasMultiBranchNavigationCount = true;
                }
            }

            return base.VisitMethodCall(node);
        }

        private static bool ContainsOtherReferencedTerminal(Expression expression)
            => ExpressionSearch.Contains(
                expression,
                node => node is MethodCallExpression call
                        && !IsBareQueryableCount(call)
                        && call.Method.DeclaringType == typeof(Queryable)
                        && ReferencedCollectionTerminalOperators.Contains(call.Method.Name)
                        && call.Arguments.Count >= 1
                        && TryFindCorrelationBase(call.Arguments[0], out _, out _));

        private static bool ContainsNavigationCount(Expression expression)
            => ExpressionSearch.Contains(expression, node => node is MethodCallExpression call && IsNavigationCount(call));

        private static bool IsNavigationCount(MethodCallExpression node)
            => IsBareQueryableCount(node)
               && node.Arguments[0] is MethodCallExpression
               {
                   Method: { Name: nameof(Queryable.Where), DeclaringType: var d },
                   Arguments: [EntityQueryRootExpression, _]
               }
               && d == typeof(Queryable);
    }

    private bool TryRewriteCollectionNavigationCount(MethodCallExpression node, [NotNullWhen(true)] out Expression? result)
    {
        result = null;

        if (!IsBareQueryableCount(node))
        {
            return false;
        }

        if (node.Arguments[0] is not MethodCallExpression
            {
                Method: { Name: nameof(Queryable.Where), DeclaringType: var whereDeclaring },
                Arguments: [EntityQueryRootExpression rootExpression, var predicateArg]
            }
            || whereDeclaring != typeof(Queryable))
        {
            return false;
        }

        // Match the InjectAfterRoot $lookup by target entity type. The multi-branch set-operation case is rejected
        // earlier by GuardAgainstMultiBranchNavigationCount.
        var targetEntityType = rootExpression.EntityType;
        var lookup = _pendingLookups.FirstOrDefault(
            l => l.InjectAfterRoot && l.TargetEntityType == targetEntityType);
        if (lookup == null)
        {
            return false;
        }

        var navigation = lookup.Navigation!;

        var predicate = predicateArg.UnwrapLambdaFromQuote();
        var innerParam = predicate.Parameters[0];
        var outerReference = FindOuterReference(predicate.Body, innerParam);
        if (outerReference == null)
        {
            return false;
        }

        // Matching by target type says nothing about THIS predicate: only the exact FK correlation of the lookup's own navigation may read its
        // array; any other Count(Where(...)) over that type is left alone. Re-verified here, not trusted to the binder that staged the lookup.
        var outerParameter = outerReference.RemoveConvert();
        while (outerParameter is MemberExpression { Expression: { } outerReceiver })
        {
            outerParameter = outerReceiver.RemoveConvert();
        }

        if (outerParameter is not ParameterExpression
            || !NativeTranslation.NativeCorrelationMatcher.TryMatchCorrelatedCollection(
                predicate.Body, navigation.DeclaringEntityType, outerParameter, targetEntityType, requireEmbedded: false,
                out var matchedNavigation)
            || matchedNavigation != navigation)
        {
            return false;
        }

        var visitedOuter = Visit(outerReference)!;

        var navClrType = navigation.ClrType;
        var fieldAccess = MqlField(
            visitedOuter, navClrType, lookup.As, _bsonSerializerFactory.GetNavigationSerializer(navigation));

        var elementType = navClrType.TryGetItemType() ?? navigation.TargetEntityType.ClrType;
        var countMethod = GetEnumerableCountMethod(node, elementType);

        result = Expression.Call(null, countMethod, fieldAccess);
        return true;
    }

    private static readonly MethodInfo QueryableAnyWithPredicateMethod = GetQueryableAnyWithPredicateMethodDefinition();

    private static MethodInfo GetQueryableAnyWithPredicateMethodDefinition()
        => ((MethodCallExpression)((Expression<Func<IQueryable<object>, Expression<Func<object, bool>>, bool>>)
            ((source, predicate) => source.Any(predicate))).Body)
            .Method.GetGenericMethodDefinition();

    private static readonly MethodInfo EnumerableAnyWithPredicateMethod = GetEnumerableAnyWithPredicateMethodDefinition();

    private static MethodInfo GetEnumerableAnyWithPredicateMethodDefinition()
        => ((MethodCallExpression)((Expression<Func<IEnumerable<object>, Func<object, bool>, bool>>)
            ((source, predicate) => source.Any(predicate))).Body)
            .Method.GetGenericMethodDefinition();

    /// <summary>
    /// Find the outer-entity reference in an FK-equality predicate body — the sub-expression rooted at a
    /// parameter other than the inner Where lambda parameter (e.g. <c>c</c> in
    /// <c>o => c.CustomerID == o.CustomerID</c>). Returns the outer parameter or member access whose
    /// ultimate parameter is the outer one.
    /// </summary>
    private static Expression? FindOuterReference(Expression body, ParameterExpression innerParam)
    {
        var finder = new OuterReferenceFinder(innerParam);
        finder.Visit(body);
        return finder.Found;
    }

    private sealed class OuterReferenceFinder(ParameterExpression innerParam)
        : System.Linq.Expressions.ExpressionVisitor
    {
        public ParameterExpression? Found { get; private set; }

        protected override Expression VisitParameter(ParameterExpression node)
        {
            // A query parameter (a captured variable, `__cutoff_0`) is a value, not the outer entity the predicate correlates with.
            if (Found == null && node != innerParam && !NativeTranslation.NativeQueryParameter.TryGetQueryParameterName(node, out _))
            {
                Found = node;
            }

            return node;
        }
    }

    private Expression? VisitContainsMethod(MethodCallExpression node)
    {
        Expression collectionExpr;
        Expression itemExpr;

        if (node is { Object: not null, Arguments.Count: 1 })
        {
            collectionExpr = node.Object;
            itemExpr = node.Arguments[0];
        }
        else if (node.Object == null && node.Arguments.Count == 2
                 && IsQueryableOrEnumerable(node.Method))
        {
            collectionExpr = node.Arguments[0];
            itemExpr = node.Arguments[1];
        }
        else
        {
            return null;
        }

        var entityRewrite = TryRewriteEntityContains(collectionExpr, itemExpr);
        if (entityRewrite != null)
        {
            return Visit(entityRewrite)!;
        }

        if (TryRewriteScalarProjectedContains(collectionExpr, itemExpr) is not MethodCallExpression any)
        {
            return null;
        }

        // The Any a scalar-projected Contains is rewritten to compares a projected value, so unlike a
        // user-written predicate its operand surfaces as data and must keep the null guard (EF-469). Only the
        // generated comparison gets that treatment: the source is visited as written, so predicates in it
        // (e.g. Where(x => x.S.ToUpper() == "")) stay unguarded.
        var source = Visit(any.Arguments[0])!;
        var savedPredicateDepth = _predicateDepth;
        _predicateDepth = 0;
        try
        {
            return any.Update(null, [source, Visit(any.Arguments[1])!]);
        }
        finally
        {
            _predicateDepth = savedPredicateDepth;
        }
    }

    /// <summary>
    /// Rewrites <c>source.Select(selector).Contains(item)</c> (scalar, not entity, projection) into
    /// <c>source.Any(x => selector(x) == item)</c>. The two are equivalent regardless of what precedes the
    /// <c>Select</c>, and routing through <c>Any</c> avoids handing the driver's LINQ provider a
    /// <c>Contains</c>-of-a-projection shape it mistranslates (CSHARP-5678 / EF-229).
    /// </summary>
    private Expression? TryRewriteScalarProjectedContains(Expression collection, Expression item)
    {
        if (collection is not MethodCallExpression { Method.Name: nameof(Queryable.Select) } selectCall
            || selectCall.Arguments.Count != 2)
            return null;

        var selectMethodDefinition = selectCall.Method.GetGenericMethodDefinition();
        var isQueryable = selectMethodDefinition == QueryableMethods.Select;
        if (!isQueryable && selectMethodDefinition != EnumerableMethods.Select)
            return null;

        var selector = selectCall.Arguments[1].UnwrapLambdaFromQuote();
        if (selector.Parameters.Count != 1)
            return null;

        var elementType = selector.Parameters[0].Type;
        var predicate = Expression.Lambda(
            Expression.Equal(selector.Body, item, liftToNull: false, method: null),
            selector.Parameters[0]);

        var anyMethod = (isQueryable ? QueryableAnyWithPredicateMethod : EnumerableAnyWithPredicateMethod)
            .MakeGenericMethod(elementType);

        return Expression.Call(null, anyMethod, selectCall.Arguments[0],
            isQueryable ? Expression.Quote(predicate) : predicate);
    }

    protected override Expression VisitBinary(BinaryExpression node)
    {
        ThrowIfRelationalComparisonOverStoredOrdering(node);
        ThrowIfComputedFromStoredValue(node);
        ThrowIfDateTimeOffsetConcatenation(node);

        if (node.NodeType is ExpressionType.Equal or ExpressionType.NotEqual)
        {
            _storedFormOperands.Add(node.Left.RemoveConvert());
            _storedFormOperands.Add(node.Right.RemoveConvert());
        }

        if (node.NodeType is ExpressionType.Equal or ExpressionType.NotEqual)
        {
            var rewrite = TryRewriteEntityEquality(node.Left, node.Right, node.NodeType);
            if (rewrite != null)
                return rewrite;
        }

        if (node.NodeType is ExpressionType.Equal or ExpressionType.NotEqual or ExpressionType.LessThan
            or ExpressionType.LessThanOrEqual or ExpressionType.GreaterThan or ExpressionType.GreaterThanOrEqual)
        {
            var leftIsWallClock = IsDateTimeOffsetWallClockMember(node.Left);
            var rightIsWallClock = IsDateTimeOffsetWallClockMember(node.Right);
            if (leftIsWallClock != rightIsWallClock)
            {
                var left = Visit(node.Left)!;
                var right = Visit(node.Right)!;
                return node.Update(
                    leftIsWallClock ? left : AsUtcWallClockConstant(left),
                    node.Conversion,
                    rightIsWallClock ? right : AsUtcWallClockConstant(right));
            }
        }

        var visited = base.VisitBinary(node);

        // A relational comparison of a nullable aggregate over a referenced collection (`c.Orders.Max(o => (int?)o.Total) < 650`): the
        // aggregation dialect orders null below every number, so the empty group would match where C# answers false.
        if (node.NodeType is ExpressionType.LessThan or ExpressionType.LessThanOrEqual or ExpressionType.GreaterThan
                or ExpressionType.GreaterThanOrEqual
            && visited is BinaryExpression comparison)
        {
            var guarded = (Expression)comparison;
            foreach (var operand in new[] { comparison.Left, comparison.Right })
            {
                if (_nullableReferencedAggregates.Contains(operand.RemoveConvert()))
                {
                    guarded = Expression.AndAlso(
                        Expression.NotEqual(operand, Expression.Constant(null, operand.Type)), guarded);
                }
            }

            return guarded;
        }

        return visited;
    }

    // DateTimeOffset.DateTime/.Date are rewritten to a UTC-labelled wall-clock value (UTC field + stored offset).
    private static bool IsDateTimeOffsetWallClockMember(Expression expression)
    {
        while (expression is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked } convert)
        {
            expression = convert.Operand;
        }

        return expression is MemberExpression
        {
            Expression.Type: var type,
            Member.Name: nameof(DateTimeOffset.DateTime) or nameof(DateTimeOffset.Date)
        } && (type == typeof(DateTimeOffset) || Nullable.GetUnderlyingType(type) == typeof(DateTimeOffset));
    }

    // The driver converts an Unspecified-kind DateTime constant to UTC using the host time zone, but the
    // other operand is already a wall-clock value, so the constant must be taken as-is (EF-473).
    private static Expression AsUtcWallClockConstant(Expression expression)
    {
        switch (expression)
        {
            case ConstantExpression { Value: DateTime { Kind: DateTimeKind.Unspecified } dateTime } constant:
                return Expression.Constant(DateTime.SpecifyKind(dateTime, DateTimeKind.Utc), constant.Type);
            case UnaryExpression { NodeType: ExpressionType.Convert } convert
                when AsUtcWallClockConstant(convert.Operand) is var operand && !ReferenceEquals(operand, convert.Operand):
                return convert.Update(operand);
            default:
                return expression;
        }
    }

    // `"a" + x.Dto`, `string.Concat(x.Dto, ...)`: the driver renders the operand as $toString over the stored
    // {DateTime, Ticks, Offset} sub-document, silently yielding BSON JSON (EF-217). A top-level projected call is not
    // client-evaluated (unlike DateTimeOffset.ToString()), so fail loudly in every position.
    private static void ThrowIfDateTimeOffsetConcatenation(Expression node)
    {
        if (MongoProjectionBindingExpressionVisitor.IsDateTimeOffsetConcatenation(node))
        {
            throw new InvalidOperationException(
                "Concatenating a DateTimeOffset into a string cannot be translated to a MongoDB query: the server has no "
                + "equivalent of the .NET formatting. Project the DateTimeOffset and build the string on the client, for "
                + "example after AsEnumerable().");
        }
    }

    /// <summary>
    /// Find an entity type in the model, preferring owned types (which require searching all entity types).
    /// </summary>
    private IEntityType? FindEntityType(Type clrType)
        => _queryContext.Context.Model.GetEntityTypes().FirstOrDefault(e => e.ClrType == clrType && e.IsOwned())
           ?? _queryContext.Context.Model.FindEntityType(clrType);

    /// <summary>
    /// Get the properties to use for entity comparison: primary key properties for non-owned entities,
    /// all CLR-mapped properties for owned entities.
    /// Returns null if no usable properties are found.
    /// </summary>
    private static IReadOnlyList<IProperty>? GetComparisonProperties(IEntityType entityType)
    {
        if (entityType.IsOwned())
        {
            var properties = entityType.GetProperties()
                .Where(p => p.PropertyInfo != null || p.FieldInfo != null) // exclude shadow properties — they have no CLR member to read a constant value from
                .ToList();
            return properties.Count > 0 ? properties : null;
        }

        return entityType.FindPrimaryKey()?.Properties;
    }

    /// <summary>
    /// Build a balanced equality expression comparing a query-side expression to a constant entity value
    /// across all comparison properties. For owned entities uses direct member access, for non-owned uses EF.Property.
    /// </summary>
    private static Expression CreateEntityEqualityExpression(
        Expression querySide, object constantEntity, IReadOnlyList<IProperty> properties,
        bool isOwned, ExpressionType nodeType = ExpressionType.Equal)
    {
        var comparisons = properties.Select(p =>
        {
            Expression queryAccess;
            Expression constantExpr;

            if (isOwned)
            {
                queryAccess = p.PropertyInfo != null
                    ? Expression.Property(querySide, p.PropertyInfo)
                    : Expression.Field(querySide, p.FieldInfo!);
                // Shadow properties are excluded by GetComparisonProperties so PropertyInfo/FieldInfo is always non-null here
                var value = p.PropertyInfo?.GetValue(constantEntity) ?? p.FieldInfo?.GetValue(constantEntity);
                constantExpr = Expression.Constant(value, p.ClrType);
            }
            else
            {
                queryAccess = CreateEfPropertyExpression(querySide, p);
                constantExpr = ExtractKeyValue(constantEntity, p);
            }

            return nodeType == ExpressionType.Equal
                ? Expression.Equal(queryAccess, constantExpr)
                : Expression.NotEqual(queryAccess, constantExpr);
        }).ToList();

        return CombineBalanced(comparisons, nodeType == ExpressionType.Equal
            ? Expression.AndAlso
            : Expression.OrElse);
    }

    /// <summary>
    /// Combine a list of expressions into a balanced binary tree using the given combiner.
    /// </summary>
    private static Expression CombineBalanced(IReadOnlyList<Expression> expressions,
        Func<Expression, Expression, BinaryExpression> combiner)
    {
        return expressions.Count switch
        {
            1 => expressions[0],
            2 => combiner(expressions[0], expressions[1]),
            _ => combiner(
                CombineBalanced(expressions.Take(expressions.Count / 2).ToList(), combiner),
                CombineBalanced(expressions.Skip(expressions.Count / 2).ToList(), combiner))
        };
    }

    private Expression? TryRewriteEntityEquality(Expression left, Expression right, ExpressionType nodeType)
    {
        var (entitySide, constantValue) = ResolveEntityComparison(left, right);
        if (entitySide == null || constantValue == null)
            return null;

        var entityType = FindEntityType(entitySide.RemoveConvert().Type);
        if (entityType == null)
            return null;

        var properties = GetComparisonProperties(entityType);
        if (properties == null)
            return null;

        return Visit(CreateEntityEqualityExpression(entitySide, constantValue, properties, entityType.IsOwned(), nodeType))!;
    }

    private Expression? TryRewriteEntityContains(Expression collection, Expression item)
    {
        var elementType = collection.Type.TryGetItemType();
        if (elementType == null)
            return null;

        var entityType = FindEntityType(elementType);
        if (entityType == null)
            return null;

        var properties = GetComparisonProperties(entityType);
        if (properties == null)
            return null;

        var constantValue = TryEvaluateToConstant(item);
        if (constantValue != null)
        {
            var parameter = Expression.Parameter(elementType, "__x");
            var predicate = CreateEntityEqualityExpression(parameter, constantValue, properties, entityType.IsOwned());
            var lambda = Expression.Lambda(predicate, parameter);

            var isQueryable = collection.Type.IsGenericType
                              && collection.Type.GetGenericTypeDefinition() == typeof(IQueryable<>);
            var anyMethod = (isQueryable ? QueryableAnyWithPredicateMethod : EnumerableAnyWithPredicateMethod)
                .MakeGenericMethod(elementType);

            return Expression.Call(null, anyMethod, collection,
                isQueryable ? Expression.Quote(lambda) : lambda);
        }

        var constantCollection = TryEvaluateToConstant(collection);
        if (constantCollection is System.Collections.IEnumerable enumerable)
        {
            var allEntities = enumerable.Cast<object?>().ToList();
            if (allEntities.Count == 0)
                return Expression.Constant(false);

            var parts = new List<Expression>();

            if (allEntities.Any(e => e == null))
                parts.Add(Expression.Equal(item, Expression.Constant(null, item.Type)));

            foreach (var entity in allEntities.Where(e => e != null))
                parts.Add(CreateEntityEqualityExpression(item, entity!, properties, entityType.IsOwned()));

            return CombineBalanced(parts, Expression.OrElse);
        }

        return null;
    }

    private (Expression? entitySide, object? constantValue) ResolveEntityComparison(Expression left, Expression right)
    {
        var result = TryResolveEntityComparison(left, right);
        return result.entitySide != null
            ? result :
            TryResolveEntityComparison(right, left); // Try swapped
    }

    private (Expression? entitySide, object? constantValue) TryResolveEntityComparison(
        Expression candidateEntity, Expression candidateConstant)
    {
        var unwrappedEntity = candidateEntity.RemoveConvert();
        var entityType = FindEntityType(unwrappedEntity.Type);
        if (entityType == null)
            return (null, null);

        // If neither side evaluates to a constant (e.g. entity == entity), we return null and let EF Core handle it
        var constantValue = TryEvaluateToConstant(candidateConstant);
        if (constantValue == null)
            return (null, null);

        return (candidateEntity, constantValue);
    }

    private object? TryEvaluateToConstant(Expression expression)
    {
        expression = expression.RemoveConvert();

        if (expression is ConstantExpression constant)
            return constant.Value;

        if (expression is MemberExpression { Expression: ConstantExpression closureConstant } member)
        {
            return member.Member switch
            {
                FieldInfo field => field.GetValue(closureConstant.Value),
                PropertyInfo prop => prop.GetValue(closureConstant.Value),
                _ => null
            };
        }

#if EF8 || EF9
        if (expression is ParameterExpression param
            && param.Name?.StartsWith(QueryCompilationContext.QueryParameterPrefix, StringComparison.Ordinal) == true
            && _queryContext.ParameterValues.TryGetValue(param.Name, out var value))
            return value;
#else
        if (expression is QueryParameterExpression queryParam)
            return _queryContext.Parameters[queryParam.Name];
#endif

        try
        {
            var lambda = Expression.Lambda<Func<object>>(Expression.Convert(expression, typeof(object)));
            return lambda.Compile()();
        }
        catch
        {
            return null;
        }
    }

    private static MethodCallExpression CreateEfPropertyExpression(Expression source, IProperty property)
    {
        var method = EFPropertyMethodInfo.MakeGenericMethod(property.ClrType);
        return Expression.Call(null, method, source, Expression.Constant(property.Name));
    }

    private static ConstantExpression ExtractKeyValue(object entity, IProperty property)
    {
        if (property.PropertyInfo == null && property.FieldInfo == null)
            throw new NotSupportedException($"Entity comparison on shadow key property '{property.Name}' is not supported.");

        var value = property.PropertyInfo?.GetValue(entity) ?? property.FieldInfo?.GetValue(entity);
        return Expression.Constant(value, property.ClrType);
    }

    private static readonly MethodInfo AsMethodInfo = GetAsMethodDefinition();

    private static MethodInfo GetAsMethodDefinition()
        => ((MethodCallExpression)((Expression<Func<IQueryable<object>, IBsonSerializer<object>, IQueryable<object>>>)
            ((source, serializer) => MongoQueryable.As(source, serializer))).Body)
            .Method.GetGenericMethodDefinition();
}
