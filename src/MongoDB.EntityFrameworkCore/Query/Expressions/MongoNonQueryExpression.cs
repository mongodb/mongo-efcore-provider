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
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Query;

namespace MongoDB.EntityFrameworkCore.Query.Expressions;

/// <summary>
/// Marker node produced by ExecuteDelete / ExecuteUpdate translation. Carries the source
/// query (collection + captured predicate chain) and, for updates, the ordered setters.
/// Recognized by <see cref="Visitors.MongoShapedQueryCompilingExpressionVisitor"/>.
/// </summary>
internal sealed class MongoNonQueryExpression : Expression
{
    public enum OperationKind { Delete, Update }

    public enum BulkStrategy { SingleCommand, TwoPhase }

    /// <summary>
    /// A single parsed <c>SetProperty</c>: the target property, the value expression, and whether that value
    /// references the entity being updated.
    /// <para>
    /// <see cref="CompiledValue"/> is a lazily-populated cache for the compile-and-evaluate fallback in
    /// <see cref="Visitors.MongoShapedQueryCompilingExpressionVisitor"/>'s execution path — see the comment there
    /// for why re-using the delegate is safe. The owning <see cref="MongoNonQueryExpression"/> is baked into the
    /// compiled query as a constant, so EF's query cache hands back this same instance on every execution and the
    /// delegate only has to be built once.
    /// </para>
    /// <para>
    /// This is a plain class rather than a <c>record</c> precisely because of that mutable slot: a field declared
    /// in a record body still participates in the synthesized <c>Equals</c>/<c>GetHashCode</c>, so populating the
    /// cache would silently change how two otherwise-identical setters compare. No code needs setter equality
    /// and no other record feature — <c>with</c>, deconstruction, printing — is used either, so dropping
    /// the record removes the question rather than leaving it to be documented and rediscovered.
    /// </para>
    /// </summary>
    public sealed class Setter(IProperty property, Expression valueExpression, bool isSelfReferencing)
    {
        public IProperty Property { get; } = property;

        public Expression ValueExpression { get; } = valueExpression;

        public bool IsSelfReferencing { get; } = isSelfReferencing;

        /// <summary>
        /// Cached compile-and-evaluate delegate; see the fallback in
        /// <c>MongoShapedQueryCompilingExpressionVisitor.EvaluateToConstant</c>. <c>volatile</c> so that publishing
        /// the reference cannot be reordered ahead of the delegate's own initialization on a weakly-ordered
        /// architecture — two threads racing to populate this slot is benign, a thread observing a half-published
        /// delegate would not be.
        /// </summary>
        internal volatile Func<object?>? CompiledValue;
    }

    public MongoNonQueryExpression(MongoQueryExpression sourceQuery, BulkStrategy strategy = BulkStrategy.SingleCommand)
    {
        SourceQuery = sourceQuery;
        Kind = OperationKind.Delete;
        Setters = [];
        Strategy = strategy;
    }

    public MongoNonQueryExpression(
        MongoQueryExpression sourceQuery,
        IReadOnlyList<Setter> setters,
        BulkStrategy strategy = BulkStrategy.SingleCommand)
    {
        SourceQuery = sourceQuery;
        Kind = OperationKind.Update;
        Setters = setters;
        Strategy = strategy;
    }

    public MongoQueryExpression SourceQuery { get; }
    public OperationKind Kind { get; }
    public IReadOnlyList<Setter> Setters { get; }
    public BulkStrategy Strategy { get; }

    private static readonly string[] BulkOperatorNames =
    [
        "ExecuteDelete", "ExecuteDeleteAsync", "ExecuteUpdate", "ExecuteUpdateAsync"
    ];

    /// <summary>
    /// Unwraps the leading ExecuteDelete / ExecuteUpdate marker call (declared on
    /// <see cref="EntityFrameworkQueryableExtensions"/>) from a captured method chain, returning the underlying
    /// source query (e.g. <c>root.Where(...)</c>). EF captures the full chain including the bulk operator as the
    /// <see cref="MongoQueryExpression.CapturedExpression"/>; walkers that scope the operation need only the source.
    /// Only the four bulk operators are unwrapped: other methods on that type (AsNoTracking, IgnoreQueryFilters, TagWith, ...) stay in
    /// the chain so the classifier can see and reject them rather than having them silently discarded.
    /// <para>
    /// An outermost auto-include wrapper is unwrapped too (<see cref="StripIncludeWrapper"/>), so every consumer of the source chain
    /// (classification, filter, two-phase id query, null-element scan) sees the same chain.
    /// </para>
    /// </summary>
    public static Expression? UnwrapBulkOperator(Expression? capturedExpression)
        => StripIncludeWrapper(
            capturedExpression is MethodCallExpression { Method: { DeclaringType: var declaringType, Name: var name } } call
            && declaringType == typeof(EntityFrameworkQueryableExtensions)
            && Array.IndexOf(BulkOperatorNames, name) >= 0
                ? call.Arguments[0]
                : capturedExpression);

    /// <summary>
    /// Removes the auto-include wrapper that navigation expansion leaves as the OUTERMOST operator when the entity type has an included
    /// navigation: always for ExecuteDelete, and for ExecuteUpdate on EF9 (#69). It only loads related data into the result, so it does
    /// not change which documents match, and a bulk operation returns none of it. Two shapes, matched narrowly (anything else stays in the
    /// chain for the classifier to reject):
    /// <list type="bullet">
    /// <item>
    /// <c>Select(e => Include(e, ...))</c>, an embedded (owned) navigation: a <c>Select</c> whose lambda body is nothing but
    /// <see cref="IncludeExpression"/>s over the lambda's own parameter.
    /// </item>
    /// <item>
    /// <c>LeftJoin(source, DbSet&lt;Related&gt;, ...).Select(ti => Include(ti.Outer, nav, ti.Inner))</c>, a REFERENCE navigation to another
    /// collection: a left-outer join (so a document whose reference is missing is still in the set, and one match at most, since it is
    /// a reference) that only feeds the include. Stripping both leaves <c>source</c>. An inner <c>Join</c>, which a required navigation may
    /// produce, is NOT accepted: it can drop documents whose reference dangles, which would change the affected set.
    /// </item>
    /// </list>
    /// Several included reference navigations arrive as ONE <c>Select</c> of nested includes over nested <c>LeftJoin</c>s, handled the same
    /// way. Repeated while the chain still starts with one wrapper.
    /// </summary>
    private static Expression? StripIncludeWrapper(Expression? expression)
    {
        while (TryStripIncludeWrapper(expression, out var source))
        {
            expression = source;
        }

        return expression;
    }

    private static bool TryStripIncludeWrapper(Expression? expression, out Expression? source)
    {
        source = null;
        if (expression is not MethodCallExpression { Method: { IsGenericMethod: true } method, Arguments: [var select, var selector] }
            || method.GetGenericMethodDefinition() != QueryableMethods.Select
            || selector.UnwrapLambdaFromQuote() is not { Parameters: [var parameter], Body: IncludeExpression outermost })
        {
            return false;
        }

        // The nested includes, outermost first, down to the entity they all include onto.
        var includes = new List<IncludeExpression>();
        Expression entity = outermost;
        while (entity is IncludeExpression nested)
        {
            includes.Add(nested);
            entity = nested.EntityExpression;
        }

        if (entity == parameter)
        {
            source = select;
            return true;
        }

        // n included reference navigations: the entity is p.Outer (n times) and include j reads p.Outer (j times).Inner, over n nested
        // LeftJoins that only feed those includes.
        var count = includes.Count;
        if (!parameter.Type.IsTransparentIdentifierType() || !IsOuterPath(entity, parameter, count))
        {
            return false;
        }

        for (var j = 0; j < count; j++)
        {
            if (includes[j].Navigation.IsCollection
                || includes[j].NavigationExpression is not MemberExpression { Member.Name: "Inner", Expression: { } owner }
                || !IsOuterPath(owner, parameter, j))
            {
                return false;
            }
        }

        var current = select;
        for (var j = 0; j < count; j++)
        {
            if (current is not MethodCallExpression
                {
                    Method: { Name: "LeftJoin", IsGenericMethod: true } join,
                    Arguments: [var joinSource, QueryRootExpression, _, _, var resultSelector]
                }
                || !(join.DeclaringType == typeof(Queryable) || join.DeclaringType?.Assembly == typeof(DbContext).Assembly)
                || !IsTransparentIdentifierOfParameters(resultSelector.UnwrapLambdaFromQuote()))
            {
                return false;
            }

            current = joinSource;
        }

        source = current;
        return true;
    }

    // parameter.Outer.Outer... (count times); count 0 is the parameter itself.
    private static bool IsOuterPath(Expression expression, ParameterExpression parameter, int count)
    {
        while (count > 0)
        {
            if (expression is not MemberExpression { Member.Name: "Outer" } member || !member.IsTransparentIdentifierOuterOrInnerAccess())
            {
                return false;
            }

            expression = member.Expression!;
            count--;
        }

        return expression == parameter;
    }

    // (o, i) => new TransparentIdentifier<TOuter, TInner>(o, i): the plain pairing EF writes for a join feeding an include.
    private static bool IsTransparentIdentifierOfParameters(LambdaExpression selector)
        => selector is { Parameters: [var outer, var inner], Body: NewExpression { Arguments: [var first, var second] } body }
           && body.Type.IsTransparentIdentifierType()
           && first == outer
           && second == inner;

#if !EF8
    /// <summary>
    /// The <see cref="System.Linq.Queryable"/> method definitions that leave a bulk delete/update's affected document set
    /// unchanged — consulted identically by <see cref="Visitors.MongoQueryableMethodTranslatingExpressionVisitor"/>'s
    /// classifier and by <see cref="Visitors.MongoShapedQueryCompilingExpressionVisitor"/>'s filter builder, so the
    /// two layers can never disagree about which operators are affected-set-neutral. <c>Where</c> and
    /// <c>Skip</c>/<c>Take</c> are handled separately by each caller (they scope, or do change the affected set,
    /// respectively) and are deliberately not part of this set.
    /// <para>
    /// On EF9+ (the only versions where bulk operations exist),
    /// <see cref="QueryableMethods"/> exposes canonical constants for every member here, including the .NET 7
    /// keyless <c>Order</c>/<c>OrderDescending</c> (added to <c>QueryableMethods</c> in EF9; absent on EF8, which
    /// is exactly why this set — and this whole member — must not compile there). Matching those constants by
    /// definition rather than by name — as every other top-level dispatch in the method-translating visitor
    /// already does — keeps overloads with materially different semantics out of the admitted set: indexed
    /// <c>Where</c>, <c>Distinct(IEqualityComparer&lt;T&gt;)</c>, <c>OrderBy(keySelector, IComparer&lt;T&gt;)</c>,
    /// <c>Take(Range)</c>. See the "Reference-equality on MethodInfo" pitfall in <c>Query/AGENTS.md</c>.
    /// <c>OfType</c> is deliberately excluded: unlike ordering and <c>Distinct</c>, a narrowing <c>OfType&lt;TDerived&gt;()</c>
    /// changes the affected set via a discriminator filter, so it belongs on the two-phase side with
    /// <c>Skip</c>/<c>Take</c>, not here — see <see cref="Visitors.MongoQueryableMethodTranslatingExpressionVisitor.ClassifyBulkSource"/>.
    /// <c>Cast</c> is excluded for the opposite reason: it does not narrow the affected set at all (this
    /// provider's <c>TranslateCast</c> is a pure shaper reshape, unlike <c>TranslateOfType</c>), so it does not
    /// belong here either, nor on the two-phase side — it is rejected outright by the same classifier.
    /// </para>
    /// <para>
    /// <c>Order</c>/<c>OrderDescending</c> are included for completeness even though they are not reachable
    /// through the public API today: EF Core normalizes <c>Order()</c>/<c>OrderDescending()</c> into
    /// <c>OrderBy(x =&gt; x)</c>/<c>OrderByDescending(x =&gt; x)</c> during preprocessing
    /// (<c>QueryableMethodNormalizingExpressionVisitor.TryNormalizeOrderAndOrderDescending</c>, unconditionally,
    /// for every source type) before either bulk visitor ever sees the literal call — so these two entries are
    /// unreachable unless that normalization is removed, but are classified correctly if it ever is.
    /// </para>
    /// </summary>
    internal static readonly IReadOnlySet<MethodInfo> AffectedSetNeutralDefinitions = new HashSet<MethodInfo>
    {
        QueryableMethods.OrderBy, QueryableMethods.OrderByDescending,
        QueryableMethods.ThenBy, QueryableMethods.ThenByDescending,
        QueryableMethods.Order, QueryableMethods.OrderDescending,
        QueryableMethods.Distinct
    };

    /// <summary>
    /// True if <paramref name="definition"/> (an open generic method definition, or a non-generic method) is one
    /// of the <see cref="System.Linq.Queryable"/> operators that does not change which documents a bulk delete/update
    /// affects. See <see cref="AffectedSetNeutralDefinitions"/> for the full rationale and the exact set.
    /// </summary>
    internal static bool IsAffectedSetNeutral(MethodInfo definition) => AffectedSetNeutralDefinitions.Contains(definition);
#endif

    public override ExpressionType NodeType => ExpressionType.Extension;
    public override System.Type Type => typeof(int);
    public override bool CanReduce => false;

    /// <summary>
    /// This node is an opaque marker: its source query and setters are consumed directly by
    /// <see cref="Visitors.MongoShapedQueryCompilingExpressionVisitor"/> and must not be rewritten by generic
    /// visitors, so no children are visited.
    /// </summary>
    protected override Expression VisitChildren(System.Linq.Expressions.ExpressionVisitor visitor) => this;
}
