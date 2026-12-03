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
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Storage;
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.Query.Expressions;

namespace MongoDB.EntityFrameworkCore.Query.Visitors;

/// <summary>
/// Captures the final query expression in the chain so it can be run against the MongoDB LINQ v3 provider while also
/// following the shape of the transformation so that the shaper may be correctly adjusted and early-terminates any
/// unsupported operations.
/// </summary>
internal sealed class MongoQueryableMethodTranslatingExpressionVisitor : QueryableMethodTranslatingExpressionVisitor
{
    private readonly MongoProjectionBindingExpressionVisitor _projectionBindingExpressionVisitor = new();
    private Expression? _finalExpression;

    /// <summary>
    /// Create a <see cref="MongoQueryableMethodTranslatingExpressionVisitor"/>.
    /// </summary>
    /// <param name="dependencies">The <see cref="QueryableMethodTranslatingExpressionVisitorDependencies"/> this visitor depends upon.</param>
    /// <param name="queryCompilationContext">The <see cref="QueryCompilationContext"/> this visitor should use to correctly translate the expressions.</param>
    public MongoQueryableMethodTranslatingExpressionVisitor(
        QueryableMethodTranslatingExpressionVisitorDependencies dependencies,
        QueryCompilationContext queryCompilationContext)
        : base(dependencies, queryCompilationContext, subquery: false)
    {
    }

    public override Expression? Visit(Expression? expression)
    {
        var result = base.Visit(expression);

        if (result == QueryCompilationContext.NotTranslatedExpression)
        {
            var originalExpression = ((MongoQueryCompilationContext)QueryCompilationContext).OriginalExpression;
            throw new InvalidOperationException(
                TranslationErrorDetails is null
                    ? CoreStrings.TranslationFailed(originalExpression?.Print())
                    : CoreStrings.TranslationFailedWithDetails(originalExpression?.Print(), TranslationErrorDetails));
        }

        return result;
    }

    private static readonly Type[] AllowedQueryableExtensions =
        [typeof(Queryable), typeof(MongoQueryableExtensions), typeof(Driver.Linq.MongoQueryable)];

    private static readonly HashSet<string> OrderingMethodNames =
    [
        nameof(Queryable.OrderBy), nameof(Queryable.OrderByDescending),
        nameof(Queryable.ThenBy), nameof(Queryable.ThenByDescending)
    ];

    /// <summary>
    /// Elides a <c>ThenBy</c>/<c>ThenByDescending</c> ordering whose key selector matches an earlier ordering
    /// already established in the same <c>OrderBy</c>/<c>ThenBy</c> chain (see <see cref="KeySelectorsMatch"/>
    /// for what "matches" means here). Once a key fully determines the sort order, re-ordering by it again -
    /// in either direction - is a no-op; left untouched, the driver's LINQ provider renders both orderings
    /// into a single <c>$sort</c> stage and MongoDB rejects the resulting document for its duplicate field
    /// name (EF-253 / CSHARP-5690). Relational EF providers already drop this kind of redundant ordering from
    /// the generated SQL, so this mirrors their behavior rather than merely working around the driver
    /// limitation. Orderings that supply an explicit <see cref="IComparer{T}"/> are left untouched (in either
    /// role - as a candidate for elision, or as prior state a later ordering could match) since a custom
    /// comparer can make an otherwise-identical key selector not actually redundant.
    /// </summary>
    internal static Expression ElideRedundantOrderings(Expression expression)
    {
        if (expression is not MethodCallExpression { Arguments.Count: > 0 } methodCall
            || !AllowedQueryableExtensions.Contains(methodCall.Method.DeclaringType))
        {
            return expression;
        }

        if (!OrderingMethodNames.Contains(methodCall.Method.Name))
        {
            var visitedSource = ElideRedundantOrderings(methodCall.Arguments[0]);
            if (ReferenceEquals(visitedSource, methodCall.Arguments[0]))
            {
                return methodCall;
            }

            var updatedArgs = methodCall.Arguments.ToArray();
            updatedArgs[0] = visitedSource;
            return methodCall.Update(methodCall.Object, updatedArgs);
        }

        // Collect the contiguous ordering chain, outer (last-applied) to inner (first-applied), then
        // reverse it so it can be replayed in chronological order.
        var chain = new List<MethodCallExpression>();
        var node = methodCall;
        while (AllowedQueryableExtensions.Contains(node.Method.DeclaringType) && OrderingMethodNames.Contains(node.Method.Name))
        {
            chain.Add(node);
            if (node.Arguments[0] is not MethodCallExpression next)
            {
                break;
            }

            node = next;
        }

        chain.Reverse();

        Expression current = ElideRedundantOrderings(chain[0].Arguments[0]);
        var seenKeys = new List<LambdaExpression>();
        foreach (var call in chain)
        {
            // OrderBy/OrderByDescending establish a brand new ordering - even mid-chain (e.g.
            // .OrderBy(k).OrderByDescending(k)) - superseding whatever came before, so only ThenBy/
            // ThenByDescending calls continue an existing chain for duplicate-detection purposes.
            if (call.Method.Name is nameof(Queryable.OrderBy) or nameof(Queryable.OrderByDescending))
            {
                seenKeys.Clear();
            }

            var keySelector = call.Arguments.Count == 2 ? call.Arguments[1].UnwrapLambdaFromQuote() : null;
            var isDuplicate = keySelector is not null && seenKeys.Any(seen => KeySelectorsMatch(seen, keySelector));

            if (keySelector is not null)
            {
                seenKeys.Add(keySelector);
            }

            if (isDuplicate)
            {
                continue;
            }

            if (ReferenceEquals(current, call.Arguments[0]))
            {
                current = call;
                continue;
            }

            var newArgs = call.Arguments.ToArray();
            newArgs[0] = current;
            current = call.Update(call.Object, newArgs);
        }

        return current;
    }

    /// <summary>
    /// Whether two ordering key selectors are both a *direct*, single-hop access to the same member of the
    /// lambda parameter (e.g. <c>x =&gt; x.CustomerId</c>), modulo the identity of their (distinct) lambda
    /// parameters. Deliberately narrow to a single hop: the driver's LINQ provider renders a direct property
    /// access as-is against its raw field path, so two orderings on the *same* directly-accessed member are
    /// what collide into a single <c>$sort</c> document with a duplicate field name (EF-253 / CSHARP-5690).
    /// Anything requiring computation - a further member hop off that property (<c>x.Name.Length</c>), a
    /// method call (<c>Math.Truncate(x.Amount)</c>), etc. - instead gets materialized by EF into its own
    /// uniquely-named projected field even when repeated, so it never collides and must not be elided here.
    /// </summary>
    internal static bool KeySelectorsMatch(LambdaExpression a, LambdaExpression b)
    {
        if (a.Parameters.Count != 1 || b.Parameters.Count != 1)
        {
            return false;
        }

        var membersA = a.Parameters[0].MatchMemberAccess<MemberInfo>(a.Body);
        var membersB = b.Parameters[0].MatchMemberAccess<MemberInfo>(b.Body);

        return membersA is [var memberA] && membersB is [var memberB] && memberA == memberB;
    }

    /// <summary>
    /// Visit the <see cref="MethodCallExpression"/> to capture the cardinality and final expression
    /// when found on a <see cref="Queryable"/> method.
    /// </summary>
    /// <param name="methodCallExpression">The <see cref="MethodCallExpression"/> to visit.</param>
    /// <returns>A <see cref="ShapedQueryExpression"/> if this method was on a <see cref="Queryable"/>,
    /// otherwise <see cref="QueryCompilationContext.NotTranslatedExpression"/>.</returns>
    protected override Expression VisitMethodCall(MethodCallExpression methodCallExpression)
    {
        _finalExpression ??= ElideRedundantOrderings(methodCallExpression);

        var method = methodCallExpression.Method;
#if !EF8
        // ExecuteDelete / ExecuteUpdate marker methods are declared on EntityFrameworkQueryableExtensions.
        // Let them through to the base, which dispatches to TranslateExecuteDelete / TranslateExecuteUpdate.
        if (method.DeclaringType == typeof(EntityFrameworkQueryableExtensions))
            return base.VisitMethodCall(methodCallExpression);
#endif
        if (!AllowedQueryableExtensions.Contains(method.DeclaringType))
            return QueryCompilationContext.NotTranslatedExpression;

        var source = Visit(methodCallExpression.Arguments[0]);
        if (source is ShapedQueryExpression shapedQueryExpression)
        {
            // EF-373: Skip/Take/Distinct composed BETWEEN two cross-collection joins has no single correct
            // position once a second join forces the $lookup-flattening fallback (see TranslateJoinCore) -
            // record that one of these occurred while at least one join is already registered so the next
            // join registration can decline rather than silently mis-position the $lookup stages.
            if (method.Name is nameof(Queryable.Skip) or nameof(Queryable.Take) or nameof(Queryable.Distinct))
            {
                ((MongoQueryExpression)shapedQueryExpression.QueryExpression).MarkPotentialJoinInterleavingOperator();
            }

            var methodDefinition = method.IsGenericMethod ? method.GetGenericMethodDefinition() : method;
            switch (method.Name)
            {
                // Operations that need tweaks
                case nameof(Queryable.Select) when methodDefinition == QueryableMethods.Select:
                case nameof(Queryable.OfType) when methodDefinition == QueryableMethods.OfType:

                // Operations that only require reshaping
                case nameof(Queryable.Any) when methodDefinition == QueryableMethods.AnyWithoutPredicate:
                case nameof(Queryable.All) when methodDefinition == QueryableMethods.All:
                case nameof(Queryable.Cast) when methodDefinition == QueryableMethods.Cast:
                case nameof(Queryable.Count) when methodDefinition == QueryableMethods.CountWithoutPredicate:
                case nameof(Queryable.LongCount) when methodDefinition == QueryableMethods.LongCountWithoutPredicate:
                case nameof(Queryable.Average) when QueryableMethods.IsAverageWithSelector(methodDefinition)
                                                    || QueryableMethods.IsAverageWithoutSelector(methodDefinition):
                case nameof(Queryable.Sum) when QueryableMethods.IsSumWithSelector(methodDefinition)
                                                || QueryableMethods.IsSumWithoutSelector(methodDefinition):
                case nameof(Queryable.Min) when methodDefinition == QueryableMethods.MinWithoutSelector
                                                || methodDefinition == QueryableMethods.MinWithSelector:
                case nameof(Queryable.Max) when methodDefinition == QueryableMethods.MaxWithoutSelector
                                                || methodDefinition == QueryableMethods.MaxWithSelector:

                // Join operations - delegate to base class which calls our Translate* overrides
                case nameof(Queryable.Join) when methodDefinition == QueryableMethods.Join:
                case nameof(Queryable.GroupJoin) when methodDefinition == QueryableMethods.GroupJoin:
#if !EF8 && !EF9
                case nameof(Queryable.LeftJoin) when methodDefinition == QueryableMethods.LeftJoin:
#endif
                case nameof(Queryable.DefaultIfEmpty) when methodDefinition == QueryableMethods.DefaultIfEmptyWithArgument
                                                           || methodDefinition == QueryableMethods.DefaultIfEmptyWithoutArgument:

                // Operations not supported, but we want to bubble through for better error messages
#if !EF8 && !EF9
                case nameof(Queryable.RightJoin) when methodDefinition == QueryableMethods.RightJoin:
#endif
                case nameof(Queryable.GroupBy) when methodDefinition == QueryableMethods.GroupByWithKeySelector
                                                    || methodDefinition == QueryableMethods.GroupByWithKeyElementSelector:
                case nameof(Queryable.Contains) when methodDefinition == QueryableMethods.Contains:
                case nameof(Queryable.Except) when methodDefinition == QueryableMethods.Except:
                case nameof(Queryable.Intersect) when methodDefinition == QueryableMethods.Intersect:
                case nameof(Queryable.SelectMany) when methodDefinition == QueryableMethods.SelectManyWithCollectionSelector:
                    {
                        if (base.VisitMethodCall(methodCallExpression) is not ShapedQueryExpression visitedShapedQueryExpression)
                        {
                            return QueryCompilationContext.NotTranslatedExpression;
                        }

                        shapedQueryExpression = visitedShapedQueryExpression;
                        break;
                    }
            }

            var newCardinality = GetResultCardinality(method);
            if (newCardinality != shapedQueryExpression.ResultCardinality)
                shapedQueryExpression = shapedQueryExpression.UpdateResultCardinality(newCardinality);

            ((MongoQueryExpression)shapedQueryExpression.QueryExpression).CapturedExpression = _finalExpression;
            return shapedQueryExpression;
        }

        return QueryCompilationContext.NotTranslatedExpression;
    }

    protected override ShapedQueryExpression TranslateSelect(ShapedQueryExpression source, LambdaExpression selector)
    {
        // Handle .Select(p => p) no-op/pass-thru
        if (selector.Body == selector.Parameters[0])
        {
            return source;
        }

        // TransparentIdentifier types are used by Join/LeftJoin/GroupJoin - allow them through

        var mongoQueryExpression = (MongoQueryExpression)source.QueryExpression;
        var newSelectorBody =
            ReplacingExpressionVisitor.Replace(selector.Parameters.Single(), source.ShaperExpression, selector.Body);
        var newShaper = _projectionBindingExpressionVisitor.Translate(mongoQueryExpression, newSelectorBody);

        return source.UpdateShaperExpression(newShaper);
    }

    protected override ShapedQueryExpression CreateShapedQueryExpression(IEntityType entityType)
    {
        var queryExpression = new MongoQueryExpression(entityType);
        return new ShapedQueryExpression(
            queryExpression,
            shaperExpression: new StructuralTypeShaperExpression(
                entityType,
                new ProjectionBindingExpression(queryExpression, new ProjectionMember(), typeof(ValueBuffer)),
                false));
    }

#if !EF8
#if EF11
    protected override Expression TranslateExecuteDelete(ShapedQueryExpression source)
#else
    protected override Expression? TranslateExecuteDelete(ShapedQueryExpression source)
#endif
    {
        var mongoQueryExpression = (MongoQueryExpression)source.QueryExpression;
        var strategy = ClassifyBulkSource(mongoQueryExpression);
        return new MongoNonQueryExpression(mongoQueryExpression, strategy);
    }

#if EF10 || EF11
#if EF11
    protected override Expression TranslateExecuteUpdate(
#else
    protected override Expression? TranslateExecuteUpdate(
#endif
        ShapedQueryExpression source,
        IReadOnlyList<ExecuteUpdateSetter> setters)
    {
        var mongoQueryExpression = (MongoQueryExpression)source.QueryExpression;
        var strategy = ClassifyBulkSource(mongoQueryExpression);
        var parsed = setters
            .Select(s => BuildSetter(mongoQueryExpression, s.PropertySelector, s.ValueExpression))
            .ToList();
        return new MongoNonQueryExpression(mongoQueryExpression, parsed, strategy);
    }
#else
    protected override Expression? TranslateExecuteUpdate(
        ShapedQueryExpression source,
        LambdaExpression setPropertyCalls)
    {
        var mongoQueryExpression = (MongoQueryExpression)source.QueryExpression;
        var strategy = ClassifyBulkSource(mongoQueryExpression);

        var parsed = new List<MongoNonQueryExpression.Setter>();
        var body = setPropertyCalls.Body;
        // The chain is built outer-to-inner: s.SetProperty(a).SetProperty(b) parses as
        // (s.SetProperty(a)).SetProperty(b) — so walk Object inward, inserting at the front
        // to preserve the user's authored order.
        while (body is MethodCallExpression
               {
                   Method: { Name: "SetProperty", DeclaringType.IsGenericType: true } setPropertyMethod
               } call
               && setPropertyMethod.DeclaringType!.GetGenericTypeDefinition() == typeof(SetPropertyCalls<>))
        {
            var selector = call.Arguments[0].UnwrapLambdaFromQuote();
            // For the self-referencing SetProperty overload the value arg is a quoted Func<T,TProp>
            // lambda; for the constant overload it is the value expression directly.
            var value = call.Arguments[1];
            parsed.Insert(0, BuildSetter(mongoQueryExpression, selector, value));
            body = call.Object!;
        }

        // EF10 validates "at least one SetProperty" before reaching the provider, but EF9 hands the raw
        // lambda straight through — so a setter lambda with no SetProperty call (e.g. an empty body or an
        // unrelated invocation) must be rejected here rather than silently running a no-op updateMany.
        if (parsed.Count == 0)
        {
            AddTranslationErrorDetails(
                "An 'ExecuteUpdate' call must specify at least one 'SetProperty' invocation, "
                + "to indicate the properties to be updated.");
            throw NonQueryTranslationFailed(
                mongoQueryExpression.CapturedExpression?.Print(), TranslationErrorDetails);
        }

        return new MongoNonQueryExpression(mongoQueryExpression, parsed, strategy);
    }
#endif

    // Resolves a setter target. The lambda parameter is typed by the source's element type, so after OfType<Cat>() it is the
    // derived type and a property declared only there is a valid target. The two-phase path then scopes the write to that type.
    // The key/discriminator guards still run against the root.
    private static IProperty? FindSetterProperty(IEntityType rootType, Type parameterType, Func<IEntityType, IProperty?> find)
    {
        var property = find(rootType);
        if (property != null || parameterType == rootType.ClrType)
        {
            return property;
        }

        var derivedType = rootType.GetDerivedTypes().FirstOrDefault(d => d.ClrType == parameterType);
        return derivedType == null ? null : find(derivedType);
    }

    /// <summary>
    /// Parses a single <c>SetProperty(selector, value)</c> into a <see cref="MongoNonQueryExpression.Setter"/>.
    /// The selector must target a mapped root scalar property of the entity; the value is classified as
    /// self-referencing (references the entity) or a constant. Unsupported targets (owned / navigation /
    /// unmapped) produce EF's canonical non-query translation failure.
    /// </summary>
    private MongoNonQueryExpression.Setter BuildSetter(
        MongoQueryExpression mongoQueryExpression,
        LambdaExpression propertySelector,
        Expression valueExpression)
    {
        var entityType = mongoQueryExpression.CollectionExpression.EntityType;

        var selectorBody = propertySelector.Body;
        while (selectorBody is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked } convert)
        {
            selectorBody = convert.Operand;
        }

        IProperty? property = null;
        if (selectorBody is MemberExpression { Expression: var memberSource } member
            && memberSource != null
            && propertySelector.Parameters.Count == 1
            && IsParameterReference(memberSource, propertySelector.Parameters[0]))
        {
            // Match on the declaring member, not the name: FindProperty(string) would also match a
            // same-named property that is not the one the selector actually referenced. The name-based
            // fallback is kept because shadow properties surfaced through a CLR member can resolve by
            // name only.
            property = FindSetterProperty(
                entityType, propertySelector.Parameters[0].Type,
                t => t.FindProperty(member.Member) ?? t.FindProperty(member.Member.Name));
        }
        // Also accept an EF.Property<TProperty>(entity, "Name") selector, e.g.
        // SetProperty(c => EF.Property<string>(c, "ContactName"), ...).
        else if (selectorBody is MethodCallExpression efPropertyCall
                 && efPropertyCall.Method.IsEFPropertyMethod()
                 && propertySelector.Parameters.Count == 1
                 && IsParameterReference(efPropertyCall.Arguments[0], propertySelector.Parameters[0])
                 && efPropertyCall.Arguments[1] is ConstantExpression { Value: string efPropertyName })
        {
            property = FindSetterProperty(entityType, propertySelector.Parameters[0].Type, t => t.FindProperty(efPropertyName));
        }

        if (property == null)
        {
            AddTranslationErrorDetails(
                "Only mapped root scalar properties can be updated by a bulk update. The setter target "
                + $"'{propertySelector.Body}' is not a mapped scalar property of '{entityType.DisplayName()}'.");
            throw NonQueryTranslationFailed(
                mongoQueryExpression.CapturedExpression?.Print(), TranslationErrorDetails);
        }

        // Reject setters on fields the provider owns. Without these guards a bulk update can rewrite a
        // document's type (the discriminator maps to _t) or attempt an immutable-_id write that only fails
        // at the server. (Concurrency tokens are deliberately NOT guarded here: bulk operations bypass the
        // change tracker and so neither check nor protect concurrency tokens, and explicitly setting one via
        // a bulk update is a supported use case, not an oversight.)
        if (property.IsPrimaryKey())
        {
            RejectSetterTarget(
                mongoQueryExpression, property,
                "it is part of the primary key, which maps to the immutable '_id' element");
        }

        if (property == entityType.FindDiscriminatorProperty())
        {
            RejectSetterTarget(
                mongoQueryExpression, property,
                "it is the type discriminator; changing it would change the entity type of the stored document");
        }

        // Classify and normalize the value expression.
        // EF9 self-referencing: value is a quoted Func<T,TProp> lambda; unwrap and detect a reference to its parameter.
        // EF10 (and EF9 constants): value is the raw value/aggregate expression; detect a reference to the
        // setter's lambda parameter.
        bool isSelfReferencing;
        Expression value;
        if (IsQuotedLambda(valueExpression))
        {
            var valueLambda = valueExpression.UnwrapLambdaFromQuote();
            value = valueLambda.Body;
            isSelfReferencing = ParameterFinder.ContainsAny(value, valueLambda.Parameters);
        }
        else
        {
            value = valueExpression;
            isSelfReferencing = ParameterFinder.ContainsAny(value, propertySelector.Parameters);
        }

        // A non-deterministic call (Guid.NewGuid, Random.Next, ...) in a value LAMBDA (`o => Guid.NewGuid().ToString()`) reads as a
        // per-document value, but is evaluated once per execution, by the client-side compile-and-evaluate fallback or by the
        // driver's partial evaluator, and written to every matched document. The non-lambda form
        // (`SetProperty(o => o.Status, Guid.NewGuid().ToString())`) is not checked: it reads as one value, and on EF10+ the C# compiler
        // evaluates it inside the caller's delegate, so the provider only ever sees the finished constant. Checking it on EF9 alone
        // would make the same code behave differently per EF version. Only calls EF leaves in the tree reach this check:
        // EF's evaluatable-expression filter keeps Guid.NewGuid, Random.Next and EF.Functions.Random, but turns
        // Random.NextDouble/NextSingle/NextInt64 and Guid.CreateVersion7 into query parameters before the provider sees them.
        if (IsQuotedLambda(valueExpression) && NonDeterministicCalls.FindFirst(value) is { } nonDeterministicCall)
        {
            AddTranslationErrorDetails(
                $"The setter for '{property.DeclaringType.DisplayName()}.{property.Name}' calls "
                + $"'{nonDeterministicCall.Method.DeclaringType!.Name}.{nonDeterministicCall.Method.Name}', which returns a different "
                + "value on each call. A bulk update evaluates the setter value once per execution, not once per document, so every "
                + "matched document would receive the same value. Evaluate the call before the update and pass the result in as a "
                + "variable if one value for all documents is intended; a distinct value per document needs SaveChanges or one update "
                + "per document.");
            throw NonQueryTranslationFailed(
                mongoQueryExpression.CapturedExpression?.Print(), TranslationErrorDetails);
        }

        if (isSelfReferencing && property.GetTypeMapping().Converter != null)
        {
            AddTranslationErrorDetails(
                $"Self-referencing ExecuteUpdate on property '{property.Name}' is not supported because it uses a value converter.");
            throw NonQueryTranslationFailed(
                mongoQueryExpression.CapturedExpression?.Print(), TranslationErrorDetails);
        }

        // A self-referencing setter renders as a single-parameter aggregation-expression lambda closed over the
        // *queried root* entity type (see RenderSelfReferencingValue/RebindSetterValueParameters in the shaped-query
        // compiling visitor, which rebind only parameters whose type equals the root TSource). EF, however, types
        // the setter lambdas' parameter over the queryable's current element type -- which is the narrowed type
        // (e.g. Cat) when the source is scoped by OfType<Cat>(), not the root (Animal). A self-reference to that
        // narrowed-type parameter can never be rebound, so the renderer would hand the driver a lambda with a free,
        // unbound variable -- confirmed empirically to surface as a confusing ExpressionNotSupportedException deep
        // in the driver's own aggregation-expression translator, wrapped in a reflection TargetInvocationException,
        // not a clean translation failure. Reject it here instead, before any of that runs, with a message that
        // actually names the limitation. Non-self-referencing (constant) setters are unaffected: SerializeConstant
        // evaluates the value directly and never builds a parameter-bound lambda, so no rebinding is involved.
        if (isSelfReferencing && propertySelector.Parameters[0].Type != entityType.ClrType)
        {
            AddTranslationErrorDetails(
                $"Self-referencing ExecuteUpdate on property '{property.Name}' cannot be combined with an 'OfType' "
                + $"type filter: the setter value references the entity as '{propertySelector.Parameters[0].Type.Name}', "
                + $"but the MongoDB provider can only evaluate a self-referencing setter against the queried root "
                + $"type ('{entityType.ClrType.Name}'). Use a constant value, compute the value first, or perform "
                + "the update via the change tracker instead.");
            throw NonQueryTranslationFailed(
                mongoQueryExpression.CapturedExpression?.Print(), TranslationErrorDetails);
        }

        return new MongoNonQueryExpression.Setter(property, value, isSelfReferencing);
    }

    private static bool IsQuotedLambda(Expression expression)
        => expression is LambdaExpression
           || expression is UnaryExpression { NodeType: ExpressionType.Quote, Operand: LambdaExpression };

    private static bool IsParameterReference(Expression expression, ParameterExpression parameter)
    {
        while (expression is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked } convert)
        {
            expression = convert.Operand;
        }

        return expression == parameter;
    }

    /// <summary>
    /// Scans an expression for a reference to any of the supplied <see cref="ParameterExpression"/>s,
    /// used to classify a bulk-update setter value as self-referencing (depends on the entity being updated).
    /// </summary>
    private sealed class ParameterFinder : ExpressionVisitor
    {
        private readonly IReadOnlyCollection<ParameterExpression> _parameters;
        private bool _found;

        private ParameterFinder(IReadOnlyCollection<ParameterExpression> parameters)
            => _parameters = parameters;

        public static bool ContainsAny(Expression expression, IReadOnlyCollection<ParameterExpression> parameters)
        {
            var finder = new ParameterFinder(parameters);
            finder.Visit(expression);
            return finder._found;
        }

        protected override Expression VisitParameter(ParameterExpression node)
        {
            if (_parameters.Contains(node))
            {
                _found = true;
            }

            return base.VisitParameter(node);
        }
    }

    /// <summary>
    /// Classifies the captured source chain of a bulk delete/update.
    /// <para>
    /// <c>Where</c> predicates scope the operation directly. <c>OrderBy</c>/<c>OrderByDescending</c>/
    /// <c>ThenBy</c>/<c>ThenByDescending</c>/<c>Order</c>/<c>OrderDescending</c>/<c>Distinct</c> do not change
    /// *which* documents are affected — ordering only matters in combination with paging, and <c>Distinct</c>
    /// over one collection's entities is a no-op because documents are already distinct by <c>_id</c> — so on
    /// their own they stay on the single-command path. See
    /// <see cref="MongoNonQueryExpression.IsAffectedSetNeutral"/> for the exact set and why it is matched by
    /// method definition rather than by name.
    /// </para>
    /// <para>
    /// <c>Skip</c>/<c>Take</c> do change the affected set and cannot be expressed as a single
    /// <c>deleteMany</c>/<c>updateMany</c>, so they require the two-phase (query target <c>_id</c>s, then act by
    /// <c>$in</c>) path. An <c>OfType</c> that <i>narrows</i> — i.e. whose generic argument differs from the
    /// queried collection's entity type — also changes the affected set and requires the same two-phase path.
    /// (<c>OfType&lt;TRoot&gt;()</c> naming the root type itself narrows nothing and deliberately stays on the
    /// single-command path; see the inline comment on that check below.) The reason <c>OfType</c> needs two
    /// phases differs from paging's: phase 1 reuses the read path's translation of the
    /// operator (which is what produces the driver's <c>{ _t: ... }</c> discriminator filter, confirmed by
    /// inspecting the wire command phase 1 sends — see <c>BulkOperationsInheritanceTests</c>), rather than the
    /// single-command path's filter builder having to reimplement discriminator filtering itself. <c>Cast</c>
    /// is deliberately <b>not</b> admitted alongside it even though it looks similar: this provider's
    /// <c>TranslateCast</c> is a pure shaper reshape with no type-scoping (unlike <c>TranslateOfType</c>, which
    /// swaps the shaper's structural type), and empirically routing <c>Cast&lt;TDerived&gt;()</c> through the
    /// two-phase path throws <c>ExpressionNotSupportedException</c> from the driver's LINQ translator before
    /// any command reaches the wire — no filter of any kind, not even a wrong one. Admitting it would trade a
    /// clear up-front rejection for a confusing failure deep in the driver, so <c>Cast</c> stays on the
    /// rejected list below. Any other operator is not expressible as a server-side bulk scope and produces
    /// EF's canonical non-query translation failure. A TPH discriminator filter expressed as a type-check
    /// predicate (e.g. <c>Where(a =&gt; a is Cat)</c>) rides along as a Where and stays on the single-command
    /// path; an explicit <c>OfType</c> call does not.
    /// </para>
    /// </summary>
    private MongoNonQueryExpression.BulkStrategy ClassifyBulkSource(MongoQueryExpression mongoQueryExpression)
    {
        var expression = MongoNonQueryExpression.UnwrapBulkOperator(mongoQueryExpression.CapturedExpression);
        var requiresTwoPhase = false;

        while (expression is MethodCallExpression methodCallExpression)
        {
            var method = methodCallExpression.Method;
            if (method.DeclaringType != typeof(Queryable))
            {
                ThrowBulkSourceNotSupported(mongoQueryExpression, method.Name);
            }

            var definition = method.IsGenericMethod ? method.GetGenericMethodDefinition() : method;

            if (definition == QueryableMethods.Where)
            {
                // Scopes the operation; BuildFilter and the read path both handle it.
            }
            else if (MongoNonQueryExpression.IsAffectedSetNeutral(definition))
            {
                // Does not change which documents are affected.
            }
            else if (definition == QueryableMethods.Skip || definition == QueryableMethods.Take)
            {
                requiresTwoPhase = true;
            }
            else if (definition == QueryableMethods.OfType)
            {
                // OfType<TRoot>() -- the queried root type itself -- is a no-op: TranslateOfType (the read path)
                // returns its source unchanged when entityType.ClrType == resultType, so there is no discriminator
                // filter to reuse and nothing to gain by paying for the two-phase transaction. Only an actual
                // narrowing OfType<TDerived>() needs it. Without this check, db.Entities.OfType<Animal>().ExecuteDelete()
                // would be split into two phases and require a transaction (failing outright on a standalone
                // deployment) while the equivalent db.Entities.ExecuteDelete() stays one deleteMany needing none -- see
                // BulkOperationsInheritanceTests for the test pinning that OfType<TRoot>() stays single-command.
                if (method.GetGenericArguments()[0] != mongoQueryExpression.CollectionExpression.EntityType.ClrType)
                {
                    // Type scoping is expressed by the driver as a { _t: ... } filter, which only the read path
                    // knows how to build. Route through two-phase so phase 1 reuses that translation rather than
                    // reimplementing discriminator filtering in BuildFilter — getting that wrong on a delete would
                    // destroy documents of the wrong type. See this method's XML doc for why Cast does not get the
                    // same treatment.
                    requiresTwoPhase = true;
                }
            }
            else
            {
                // Cast falls through to here, same as before OfType was admitted -- see this method's XML doc.
                ThrowBulkSourceNotSupported(mongoQueryExpression, method.Name);
            }

            expression = methodCallExpression.Arguments[0];
        }

        return requiresTwoPhase
            ? MongoNonQueryExpression.BulkStrategy.TwoPhase
            : MongoNonQueryExpression.BulkStrategy.SingleCommand;
    }

    [DoesNotReturn]
    private void RejectSetterTarget(MongoQueryExpression mongoQueryExpression, IProperty property, string reason)
    {
        AddTranslationErrorDetails(
            $"The property '{property.DeclaringType.DisplayName()}.{property.Name}' cannot be updated by a bulk "
            + $"update because {reason}.");
        throw NonQueryTranslationFailed(
            mongoQueryExpression.CapturedExpression?.Print(), TranslationErrorDetails);
    }

    // EF11 dropped the "with details" message: the details travel as the inner exception instead.
    internal static InvalidOperationException NonQueryTranslationFailed(
        object? expression, string? details, Exception? innerException = null)
#if EF11
        => new(CoreStrings.NonQueryTranslationFailed(expression), innerException ?? new InvalidOperationException(details));
#else
        => new(CoreStrings.NonQueryTranslationFailedWithDetails(expression, details), innerException);
#endif

    [DoesNotReturn]
    private void ThrowBulkSourceNotSupported(MongoQueryExpression mongoQueryExpression, string operatorName)
    {
        AddTranslationErrorDetails(
            $"The '{operatorName}' operator is not supported in a bulk delete or update. Only 'Where' predicates "
            + "and the 'OrderBy', 'OrderByDescending', 'ThenBy', 'ThenByDescending', 'Order', 'OrderDescending', "
            + "'Skip', 'Take', 'Distinct', and 'OfType' operators can scope a bulk operation.");
        throw NonQueryTranslationFailed(
            mongoQueryExpression.CapturedExpression?.Print(), TranslationErrorDetails);
    }
#endif

    private static ResultCardinality GetResultCardinality(MethodInfo method)
    {
        var genericMethod = method.IsGenericMethod ? method.GetGenericMethodDefinition() : null;
        switch (method.Name)
        {
            // Singles
            case nameof(Queryable.All)
                when genericMethod == QueryableMethods.All:
            case nameof(Queryable.Any)
                when genericMethod == QueryableMethods.AnyWithoutPredicate:
            case nameof(Queryable.Any)
                when genericMethod == QueryableMethods.AnyWithPredicate:
            case nameof(Queryable.Average)
                when QueryableMethods.IsAverageWithoutSelector(method) || QueryableMethods.IsAverageWithSelector(method):
            case nameof(Queryable.Contains)
                when genericMethod == QueryableMethods.Contains:
            case nameof(Queryable.Count)
                when genericMethod == QueryableMethods.CountWithoutPredicate:
            case nameof(Queryable.Count)
                when genericMethod == QueryableMethods.CountWithPredicate:
            case nameof(Queryable.ElementAt)
                when genericMethod == QueryableMethods.ElementAt:
            case nameof(Queryable.First)
                when genericMethod == QueryableMethods.FirstWithoutPredicate ||
                     genericMethod == QueryableMethods.FirstWithPredicate:
            case nameof(Queryable.Last)
                when genericMethod == QueryableMethods.LastWithoutPredicate ||
                     genericMethod == QueryableMethods.LastWithPredicate:
            case nameof(Queryable.LongCount)
                when genericMethod == QueryableMethods.LongCountWithoutPredicate ||
                     genericMethod == QueryableMethods.LongCountWithPredicate:
            case nameof(Queryable.Max)
                when genericMethod == QueryableMethods.MaxWithoutSelector || genericMethod == QueryableMethods.MaxWithSelector:
            case nameof(Queryable.Min)
                when genericMethod == QueryableMethods.MinWithoutSelector || genericMethod == QueryableMethods.MinWithSelector:
            case nameof(Queryable.Single)
                when genericMethod == QueryableMethods.SingleWithoutPredicate ||
                     genericMethod == QueryableMethods.SingleWithPredicate:
            case nameof(Queryable.Sum)
                when QueryableMethods.IsSumWithoutSelector(method) || QueryableMethods.IsSumWithSelector(method):

                return ResultCardinality.Single;

            // Single or defaults
            case nameof(Queryable.ElementAtOrDefault)
                when genericMethod == QueryableMethods.ElementAtOrDefault:
            case nameof(Queryable.FirstOrDefault)
                when genericMethod == QueryableMethods.FirstOrDefaultWithoutPredicate ||
                     genericMethod == QueryableMethods.FirstOrDefaultWithPredicate:
            case nameof(Queryable.LastOrDefault)
                when genericMethod == QueryableMethods.LastOrDefaultWithoutPredicate ||
                     genericMethod == QueryableMethods.LastOrDefaultWithPredicate:
            case nameof(Queryable.SingleOrDefault)
                when genericMethod == QueryableMethods.SingleOrDefaultWithoutPredicate ||
                     genericMethod == QueryableMethods.SingleOrDefaultWithPredicate:

                return ResultCardinality.SingleOrDefault;
        }

        return ResultCardinality.Enumerable;
    }

    protected override ShapedQueryExpression? TranslateOfType(ShapedQueryExpression source, Type resultType)
    {
        if (source.ShaperExpression is StructuralTypeShaperExpression entityShaperExpression)
        {
            if (entityShaperExpression.StructuralType is not IEntityType entityType)
            {
                throw new NotSupportedException($"Complex type '{entityShaperExpression.StructuralType.DisplayName()
                }' not supported in MongoDB.");
            }

            if (entityType.ClrType == resultType) return source;

            var resultEntityType = entityType.Model.FindEntityType(resultType);
            if (resultEntityType != null)
            {
                return source.UpdateShaperExpression(entityShaperExpression.WithType(resultEntityType));
            }
        }

        return null;
    }

    #region Methods that just require shaper reshaping

    protected override ShapedQueryExpression TranslateAll(ShapedQueryExpression source, LambdaExpression predicate) =>
        ReshapeShaperExpression(source, typeof(bool));

    protected override ShapedQueryExpression TranslateAny(ShapedQueryExpression source, LambdaExpression? predicate)
        => ReshapeShaperExpression(source, typeof(bool));

    protected override ShapedQueryExpression TranslateAverage(ShapedQueryExpression source, LambdaExpression? selector,
        Type resultType)
        => ReshapeShaperExpression(source, resultType);

    protected override ShapedQueryExpression TranslateCast(ShapedQueryExpression source, Type castType)
        => ReshapeShaperExpression(source, castType);

    protected override ShapedQueryExpression TranslateContains(ShapedQueryExpression source, Expression item)
        => ReshapeShaperExpression(source, typeof(bool)); // We don't support but a later step has a better error message

    protected override ShapedQueryExpression TranslateCount(ShapedQueryExpression source, LambdaExpression? predicate)
        => ReshapeShaperExpression(source, typeof(int));

    protected override ShapedQueryExpression TranslateLongCount(ShapedQueryExpression source, LambdaExpression? predicate)
        => ReshapeShaperExpression(source, typeof(long));

    protected override ShapedQueryExpression TranslateMax(ShapedQueryExpression source, LambdaExpression? selector,
        Type resultType) => ReshapeShaperExpression(source, resultType);

    protected override ShapedQueryExpression TranslateMin(ShapedQueryExpression source, LambdaExpression? selector,
        Type resultType) => ReshapeShaperExpression(source, resultType);

    protected override ShapedQueryExpression TranslateSum(ShapedQueryExpression source, LambdaExpression? selector,
        Type resultType) => ReshapeShaperExpression(source, resultType);

    private static ShapedQueryExpression ReshapeShaperExpression(ShapedQueryExpression source, Type returnType)
        => source.UpdateShaperExpression(
            Expression.Convert(
                new ProjectionBindingExpression(
                    source.QueryExpression, new ProjectionMember(), returnType.MakeNullable()), returnType));

    #endregion

    #region Never called by visit as translation is handled by C# Driver LINQ (with some minor tweaks)

    protected override QueryableMethodTranslatingExpressionVisitor CreateSubqueryVisitor()
        => throw new NotSupportedException("Subqueries are not supported by MongoDB.");

    protected override ShapedQueryExpression? TranslateConcat(ShapedQueryExpression source1, ShapedQueryExpression source2)
        => null;

    protected override ShapedQueryExpression? TranslateDefaultIfEmpty(ShapedQueryExpression source, Expression? defaultValue)
        => null;

    protected override ShapedQueryExpression? TranslateDistinct(ShapedQueryExpression source)
        => null;

    protected override ShapedQueryExpression? TranslateElementAtOrDefault(ShapedQueryExpression source,
        Expression index, bool returnDefault)
        => null;

    protected override ShapedQueryExpression? TranslateExcept(ShapedQueryExpression source1, ShapedQueryExpression source2)
        => null;

    protected override ShapedQueryExpression? TranslateFirstOrDefault(ShapedQueryExpression source, LambdaExpression? predicate,
        Type returnType, bool returnDefault)
        => null;

    protected override ShapedQueryExpression? TranslateGroupBy(ShapedQueryExpression source, LambdaExpression keySelector,
        LambdaExpression? elementSelector, LambdaExpression? resultSelector)
        => null;

    protected override ShapedQueryExpression? TranslateGroupJoin(ShapedQueryExpression outer, ShapedQueryExpression inner,
        LambdaExpression outerKeySelector, LambdaExpression innerKeySelector, LambdaExpression resultSelector)
        => TranslateJoinCore(outer, inner, outerKeySelector, innerKeySelector, resultSelector, isLeftOuter: true);

    protected override ShapedQueryExpression? TranslateIntersect(ShapedQueryExpression source1, ShapedQueryExpression source2)
        => null;

    protected override ShapedQueryExpression? TranslateLeftJoin(ShapedQueryExpression outer, ShapedQueryExpression inner,
        LambdaExpression outerKeySelector, LambdaExpression innerKeySelector, LambdaExpression resultSelector)
        => TranslateJoinCore(outer, inner, outerKeySelector, innerKeySelector, resultSelector, isLeftOuter: true);

#if !EF8 && !EF9
    protected override ShapedQueryExpression? TranslateRightJoin(ShapedQueryExpression outer, ShapedQueryExpression inner,
        LambdaExpression outerKeySelector, LambdaExpression innerKeySelector, LambdaExpression resultSelector) =>
        null;
#endif

#if EF11
    protected override ShapedQueryExpression? TranslateFullJoin(ShapedQueryExpression outer, ShapedQueryExpression inner,
        LambdaExpression outerKeySelector, LambdaExpression innerKeySelector, LambdaExpression resultSelector) =>
        null;
#endif

    protected override ShapedQueryExpression? TranslateJoin(ShapedQueryExpression outer, ShapedQueryExpression inner,
        LambdaExpression outerKeySelector, LambdaExpression innerKeySelector, LambdaExpression resultSelector)
        => TranslateJoinCore(outer, inner, outerKeySelector, innerKeySelector, resultSelector, isLeftOuter: false);

    // isLeftOuter carries the LINQ operator's join semantics to the emitted $lookup/$unwind: Join is inner,
    // LeftJoin/GroupJoin are left-outer. EF lowers a REQUIRED reference navigation to Queryable.Join, which
    // is what makes it drop principals with a dangling foreign key, matching relational EF Core.
    private static ShapedQueryExpression? TranslateJoinCore(
        ShapedQueryExpression outer, ShapedQueryExpression inner,
        LambdaExpression outerKeySelector, LambdaExpression innerKeySelector, LambdaExpression resultSelector, bool isLeftOuter)
    {
        var outerQueryExpression = (MongoQueryExpression)outer.QueryExpression;
        var innerQueryExpression = (MongoQueryExpression)inner.QueryExpression;

        var innerEntityType = innerQueryExpression.CollectionExpression.EntityType;
        outerQueryExpression.AddInnerCollection(innerEntityType);

        // Record THIS join up front. One entry per join rather than per target entity type, so a second
        // join onto an already-joined entity type still triggers the flattening below (EF-375), and so a
        // later hop can find this one by position - see AnalyzeKeySelectorTarget (EF-372).
        var joinInfo = outerQueryExpression.AddJoin(innerEntityType, isLeftOuter);

        // EF-373: decide "is this the second-or-later join" from the join list itself, not from
        // InnerCollections.Count - InnerCollections is keyed by IEntityType and dedups two navigations
        // that join to the SAME target collection (e.g. a self-join or two sibling joins - EF-375), which
        // would otherwise let this guard - and the interleaving flag it depends on - go unchecked for that
        // shape.
        if (outerQueryExpression.Joins.Count > 1 && outerQueryExpression.HasInterleavingOperatorSinceLastJoin)
        {
            throw new NotSupportedException(
                "A 'Skip', 'Take', or 'Distinct' operator composed between two cross-collection "
                + "joins (e.g. from 'Include'/'ThenInclude' or an explicit 'Join') is not supported. "
                + "Move the operator so that it is not interleaved between the joins.");
        }

        // Rebind the inner entity's projection to the outer MongoQueryExpression.
        // The inner shaper has a StructuralTypeShaperExpression bound to the inner MongoQueryExpression.
        // We need to migrate that projection to the outer query expression so the entity path
        // shaper can read inner entity properties from the $lookup result field.
        var reboundInnerShaper = RebindInnerShaperToOuterQuery(
            inner.ShaperExpression, innerQueryExpression, outerQueryExpression, outerKeySelector, innerKeySelector, joinInfo);

        var newResultSelector = ReplacingExpressionVisitor.Replace(
            resultSelector.Parameters[0], outer.ShaperExpression,
            ReplacingExpressionVisitor.Replace(
                resultSelector.Parameters[1], reboundInnerShaper,
                resultSelector.Body));

        return outer.UpdateShaperExpression(newResultSelector);
    }

    private static Expression RebindInnerShaperToOuterQuery(
        Expression innerShaper,
        MongoQueryExpression innerQueryExpression,
        MongoQueryExpression outerQueryExpression,
        LambdaExpression outerKeySelector,
        LambdaExpression innerKeySelector,
        JoinInfo joinInfo)
    {
        if (innerShaper is not StructuralTypeShaperExpression structuralShaper
            || structuralShaper.ValueBufferExpression is not ProjectionBindingExpression innerBinding)
        {
            return innerShaper;
        }

        // Get the inner entity's projection from the inner query expression
        EntityProjectionExpression? innerEntityProjection = null;
        if (innerBinding.ProjectionMember is { } member)
        {
            innerEntityProjection = innerQueryExpression.GetMappedProjection(member) as EntityProjectionExpression;
        }

        if (innerEntityProjection == null)
        {
            return innerShaper;
        }

        // Find the navigation for this join using the FK property from the outer key selector.
        var innerEntityType = innerEntityProjection.EntityType;
        var outerEntityType = outerQueryExpression.CollectionExpression.EntityType;
        var fkPropertyName = outerKeySelector.Body.TryGetSimplePropertyName();

        // joinInfo was already appended to Joins (by AddJoin, in TranslateJoinCore), so exclude it to get
        // the count of PRIOR joins only.
        var priorJoinCount = outerQueryExpression.Joins.Count - 1;

        // The outer key selector's FK-access target tells us whether this join reads directly off the
        // root entity or off a previously-joined intermediate (e.g. the second ".Manager" in
        // Employee.Manager.Manager): a pure ".Outer"* chain reaches the root, one ending in ".Inner"
        // reaches a prior hop. Checking this structurally (not by comparing entity types) is required for
        // self-referencing chains, where the target and through entity types are the same.
        //
        // A key selector can also reach the FK property through an owned/embedded navigation nested
        // inside the root or the through-hop (e.g. Buyer.Address.RegionId, EF-380): PeelEmbeddedSegments
        // strips those leading member accesses (closest to the FK property) before the Outer/Inner walk
        // runs, so the walk still sees a pure Outer/Inner chain.
        var (outerInnerTarget, embeddedSegments) = PeelEmbeddedSegments(
            GetKeySelectorTargetObject(outerKeySelector.Body), outerKeySelector.Parameters[0]);
        var (isDirectFromRoot, throughLevel) = AnalyzeKeySelectorTarget(
            outerInnerTarget, outerKeySelector.Parameters[0], priorJoinCount);

        INavigation? navigation = null;
        JoinInfo? throughJoin = null;
        string? embeddedPath = null;

        IEntityType? anchorEntityType = null;
        if (isDirectFromRoot)
        {
            anchorEntityType = outerEntityType;
        }
        else if (throughLevel is { } level && level >= 1 && level <= priorJoinCount)
        {
            // Transitive join: resolve the navigation on the join hop the key selector actually reaches
            // through (found by position, not by IEntityType — see above) and remember it so the
            // $lookup's localField can be prefixed with that intermediate's alias.
            throughJoin = outerQueryExpression.Joins[level - 1];
            anchorEntityType = throughJoin.InnerEntityType;
        }

        if (anchorEntityType != null)
        {
            // Walk any embedded segments via the navigation graph (not CLR type) so sibling owned
            // navigations sharing a CLR type (e.g. ShippingAddress/BillingAddress) resolve to the right
            // one, using each segment's mapped element name for the $lookup localField path.
            var searchEntityType = anchorEntityType;
            if (embeddedSegments.Count > 0)
            {
                var elementSegments = new List<string>();
                foreach (var segment in embeddedSegments)
                {
                    if (searchEntityType.FindNavigation(segment) is not { } segmentNavigation)
                    {
                        // Can't resolve this embedded path — fall back to searching the anchor itself, as
                        // if there were no embedded segments (matches pre-EF-380 behavior).
                        searchEntityType = anchorEntityType;
                        elementSegments = null;
                        break;
                    }

                    searchEntityType = segmentNavigation.TargetEntityType;
                    elementSegments.Add(searchEntityType.GetContainingElementName() ?? segment);
                }

                if (elementSegments is { Count: > 0 })
                {
                    embeddedPath = string.Join(".", elementSegments);
                }
            }

            if (fkPropertyName != null)
            {
                // IsOnDependent disambiguates a self-referencing relationship declared with both a
                // reference nav (e.g. Manager) and its inverse collection nav (e.g. DirectReports):
                // both share the same IForeignKey, so matching on ForeignKey.Properties alone matches
                // either one, and picking the collection nav flips the $lookup's join direction
                // (LookupExpression branches on Navigation.IsOnDependent).
                navigation = searchEntityType.GetNavigations()
                    .FirstOrDefault(n => n.TargetEntityType == innerEntityType
                                         && n.IsOnDependent
                                         && n.ForeignKey.Properties.Any(p => p.Name == fkPropertyName));
            }

            navigation ??= searchEntityType.GetNavigations()
                .FirstOrDefault(n => n.TargetEntityType == innerEntityType);
        }

        // Document-shape decision (single source of truth): the driver's native LeftJoin
        // (producing { _outer, _inner }) is only viable for a SINGLE reference join. As soon
        // as a second cross-collection join appears we must flatten everything to root-level
        // $lookup + $unwind fields ("_lookup_<Navigation>") — the driver can't nest multiple
        // joins as _outer/_inner. Rather than toggle a mutable flag, we register the forced-unwind
        // lookups; MongoQueryExpression.UsesDriverJoinFields is then computed from that state and
        // never contradicts the emitted pipeline.
        //
        // Each cross-collection projection carries its OWNING navigation and a stable
        // "_lookup_<Navigation>" alias. The shaper derives the field it reads from that navigation
        // plus the computed UsesDriverJoinFields flag (driver-native => "_inner"; flat => the
        // "_lookup_<Navigation>" alias), so the projection is never retroactively rewritten.
        joinInfo.Navigation = navigation;
        joinInfo.Alias = UniquifyLookupAlias(
            navigation != null
                ? Expressions.LookupExpression.GetLookupAlias(navigation)
                : $"_lookup_{innerEntityType.ShortName()}",
            outerQueryExpression,
            joinInfo);

        if (navigation != null)
        {
            var lookup = new Expressions.LookupExpression(navigation, forceUnwind: true)
            {
                As = joinInfo.Alias,
                PreserveNullAndEmptyArrays = joinInfo.IsLeftOuter
            };
            if (throughJoin != null)
            {
                // Transitive join: match against the already-unwound intermediate document; an
                // owned/embedded navigation (EF-380) inserts its path between the intermediate's alias
                // and the field.
                var throughAlias = embeddedPath != null ? $"{throughJoin.Alias}.{embeddedPath}" : throughJoin.Alias;
                lookup.LocalField = $"{throughAlias}.{lookup.LocalField}";
            }
            else if (embeddedPath != null)
            {
                // Direct from root, but through an owned/embedded navigation (EF-380).
                lookup.LocalField = $"{embeddedPath}.{lookup.LocalField}";
            }

            joinInfo.Lookup = lookup;
        }
        else if (fkPropertyName != null)
        {
            // Bare key-equality Join hop with no model navigation (EF-377): there's no navigation to
            // build a $lookup from, so build one directly from the raw outer/inner key property paths.
            // The FK-owning entity type is the root when isDirectFromRoot, or the through-hop's target
            // otherwise; the localField is scoped by the through-hop's alias the same way a
            // navigation-bearing transitive hop is above.
            var fkOwnerEntityType = throughJoin?.InnerEntityType ?? outerEntityType;
            var innerKeyPropertyName = innerKeySelector.Body.TryGetSimplePropertyName();
            var outerProperty = fkOwnerEntityType.FindProperty(fkPropertyName);
            var innerProperty = innerKeyPropertyName != null ? innerEntityType.FindProperty(innerKeyPropertyName) : null;
            if (outerProperty != null && innerProperty != null)
            {
                // GetFieldPath, not GetElementName(): a composite-primary-key component is stored under _id
                // ("_id.ProductId"), so the bare element name names no field and the $lookup matches nothing
                // (EF-456).
                var outerFieldPath = Expressions.LookupExpression.GetFieldPath(outerProperty);
                var localField = throughJoin != null
                    ? $"{throughJoin.Alias}.{outerFieldPath}"
                    : outerFieldPath;

                joinInfo.Lookup = new Expressions.LookupExpression(
                    innerEntityType, innerEntityType.GetCollectionName(), localField,
                    Expressions.LookupExpression.GetFieldPath(innerProperty),
                    joinInfo.Alias, forceUnwind: true)
                {
                    PreserveNullAndEmptyArrays = joinInfo.IsLeftOuter
                };
            }
        }

        // The trigger counts JOINS, not distinct target entity types: two joins onto the same type must
        // flatten just like two joins onto different ones (EF-375), and a chained hop through a prior
        // join (!isDirectFromRoot) always needs its own field too.
        var isSecondOrLaterJoin = outerQueryExpression.Joins.Count > 1;
        if (isSecondOrLaterJoin)
        {
            // Register this join's $lookup, then every prior join's — each carries its own lookup built
            // (with its own left-outer/inner-ness, navigation-or-raw-key info, and any transitive
            // localField prefix) from what it actually resolved at the time IT was processed, so
            // same-typed sibling joins, self-referencing chains, and navigation-less hops (EF-377) are
            // never confused. AddLookup dedupes by alias, so re-adding an already-registered prior
            // lookup here is a no-op.
            if (joinInfo.Lookup != null)
            {
                outerQueryExpression.AddLookup(joinInfo.Lookup);
            }

            foreach (var priorJoin in outerQueryExpression.Joins)
            {
                if (priorJoin.Lookup != null && !ReferenceEquals(priorJoin, joinInfo))
                {
                    outerQueryExpression.AddLookup(priorJoin.Lookup);
                }
            }
        }

        // For the lone driver-native reference the shaper maps this alias to "_inner"; in flat mode it
        // reads this "_lookup_<Navigation>" field directly.
        var lookupAlias = joinInfo.Alias;

        Expression parentAccess = new RootReferenceExpression(outerEntityType);
        ObjectAccessExpression lookupAccessExpression = navigation != null
            ? new NavigationObjectAccessExpression(navigation, parentAccess, false, lookupAlias)
            : new EntityTypeObjectAccessExpression(innerEntityType, parentAccess, false, lookupAlias);
        var newInnerProjection = new EntityProjectionExpression(innerEntityType, lookupAccessExpression);

        // Register on the outer query expression and create a new binding
        var projectionIndex = outerQueryExpression.AddToProjection(newInnerProjection);

        return structuralShaper.Update(
            new ProjectionBindingExpression(outerQueryExpression, projectionIndex, typeof(ValueBuffer)));
    }

    /// <summary>
    /// Extracts the object an outer key selector's body reads a property FROM — the "x" in
    /// <c>x.Foo</c> or <c>EF.Property(x, "Foo")</c> — used to determine whether the selector reaches the
    /// root entity or a prior join's result. See <see cref="AnalyzeKeySelectorTarget"/>.
    /// </summary>
    private static Expression? GetKeySelectorTargetObject(Expression body)
        => body.RemoveConvert() switch
        {
            MemberExpression member => member.Expression,
            MethodCallExpression call when call.Method.IsEFPropertyMethod() && call.Arguments.Count == 2 => call.Arguments[0],
            _ => null
        };

    /// <summary>
    /// Strips leading member/<c>EF.Property</c> accesses off <paramref name="targetObject"/> that are
    /// NOT part of the join chain's synthetic <c>Outer</c>/<c>Inner</c> transparent-identifier plumbing —
    /// i.e. real navigation hops through an owned/embedded type nested inside the root or a prior join
    /// (e.g. the "Address" in <c>x.Inner.Address.RegionId</c>, EF-380). Returns what's left (handed to
    /// <see cref="AnalyzeKeySelectorTarget"/> to resolve against the root/prior-join chain) plus the
    /// stripped segment names in root-to-leaf order.
    /// </summary>
    private static (Expression? RemainingTarget, List<string> EmbeddedSegments) PeelEmbeddedSegments(
        Expression? targetObject, ParameterExpression parameter)
    {
        var embeddedSegments = new List<string>();
        var current = targetObject;
        while (current != null && !ReferenceEquals(current, parameter))
        {
            var (name, next) = current.RemoveConvert() switch
            {
                MemberExpression member when member.IsTransparentIdentifierOuterOrInnerAccess() => (null, null),
                MemberExpression member => (member.Member.Name, member.Expression),
                MethodCallExpression call when call.Method.IsEFPropertyMethod()
                    && call.Arguments.Count == 2
                    && call.Arguments[1] is ConstantExpression { Value: string propertyName } => (propertyName, call.Arguments[0]),
                _ => (null, null)
            };

            if (name == null || next == null)
            {
                // Either we've reached the Outer/Inner chain plumbing, or an unrecognized shape — either
                // way, hand off the rest to AnalyzeKeySelectorTarget as-is.
                break;
            }

            embeddedSegments.Insert(0, name);
            current = next;
        }

        return (current, embeddedSegments);
    }

    /// <summary>
    /// Walks a chain of <c>.Outer</c>/<c>.Inner</c> member accesses from <paramref name="targetObject"/>
    /// down to <paramref name="parameter"/> to determine whether the selector reads the root entity's own
    /// property (a pure <c>.Outer</c>* chain, or the bare parameter) or a prior hop's result (a chain
    /// ending in <c>.Inner</c>). Each <c>.Outer</c> step walks one hop back toward the root, and a
    /// terminal <c>.Inner</c> at some step resolves to that
    /// step's join (1-based, oldest first).
    /// </summary>
    private static (bool IsDirectFromRoot, int? ThroughLevel) AnalyzeKeySelectorTarget(
        Expression? targetObject, ParameterExpression parameter, int priorJoinCount)
    {
        if (targetObject == null)
        {
            return (false, null);
        }

        var steps = new List<string>();
        var cur = targetObject;
        while (cur is MemberExpression step && step.IsTransparentIdentifierOuterOrInnerAccess())
        {
            steps.Add(step.Member.Name);
            cur = step.Expression!;
        }

        if (!ReferenceEquals(cur, parameter))
        {
            // Not a recognizable Outer/Inner chain rooted at our parameter — only treat as direct when
            // the target object IS the parameter itself (no chain at all).
            return (ReferenceEquals(targetObject, parameter), null);
        }

        steps.Reverse();
        var level = priorJoinCount;
        foreach (var step in steps)
        {
            if (step == "Outer")
            {
                level--;
            }
            else
            {
                return (false, level);
            }
        }

        return (true, null);
    }

    /// <summary>
    /// Disambiguates a join's <c>_lookup_&lt;Navigation&gt;</c> alias against joins already registered.
    /// Two joins can resolve the same navigation (a LINQ cross product), so each needs its own
    /// <c>$lookup</c> output field; the first claimant keeps the unsuffixed name.
    /// </summary>
    private static string UniquifyLookupAlias(
        string baseAlias, MongoQueryExpression queryExpression, JoinInfo joinInfo)
    {
        var alias = baseAlias;
        var suffix = 0;
        while (queryExpression.Joins.Any(j => !ReferenceEquals(j, joinInfo) && j.Alias == alias))
        {
            alias = $"{baseAlias}_{++suffix}";
        }

        return alias;
    }

    protected override ShapedQueryExpression? TranslateLastOrDefault(ShapedQueryExpression source, LambdaExpression? predicate,
        Type returnType, bool returnDefault)
        => null;

    protected override ShapedQueryExpression? TranslateOrderBy(ShapedQueryExpression source, LambdaExpression keySelector,
        bool ascending)
        => null;

    protected override ShapedQueryExpression? TranslateReverse(ShapedQueryExpression source)
        => null;

    protected override ShapedQueryExpression? TranslateSelectMany(ShapedQueryExpression source, LambdaExpression collectionSelector,
        LambdaExpression resultSelector)
        => null;

    protected override ShapedQueryExpression? TranslateSelectMany(ShapedQueryExpression source, LambdaExpression selector)
        => null;

    protected override ShapedQueryExpression? TranslateSingleOrDefault(ShapedQueryExpression source, LambdaExpression? predicate,
        Type returnType, bool returnDefault)
        => null;

    protected override ShapedQueryExpression? TranslateSkip(ShapedQueryExpression source, Expression count)
        => null;

    protected override ShapedQueryExpression? TranslateSkipWhile(ShapedQueryExpression source, LambdaExpression predicate)
        => null;

    protected override ShapedQueryExpression? TranslateTake(ShapedQueryExpression source, Expression count)
        => null;

    protected override ShapedQueryExpression? TranslateTakeWhile(ShapedQueryExpression source, LambdaExpression predicate)
        => null;

    protected override ShapedQueryExpression? TranslateThenBy(ShapedQueryExpression source, LambdaExpression keySelector,
        bool ascending) => null;

    protected override ShapedQueryExpression? TranslateUnion(ShapedQueryExpression source1, ShapedQueryExpression source2)
        => null;

    protected override ShapedQueryExpression? TranslateWhere(ShapedQueryExpression source, LambdaExpression predicate)
        => null;

    #endregion
}
