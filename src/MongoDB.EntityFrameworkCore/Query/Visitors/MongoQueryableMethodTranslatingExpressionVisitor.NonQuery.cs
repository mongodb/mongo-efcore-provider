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
using MongoDB.EntityFrameworkCore.Query.NativeTranslation;
using MongoDB.EntityFrameworkCore.Query.NativeTranslation.Stages;

namespace MongoDB.EntityFrameworkCore.Query.Visitors;

// ExecuteDelete/ExecuteUpdate translation into a MongoNonQueryExpression.
internal sealed partial class MongoQueryableMethodTranslatingExpressionVisitor
{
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
}
