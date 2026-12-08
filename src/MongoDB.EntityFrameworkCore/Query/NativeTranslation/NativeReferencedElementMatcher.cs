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

using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Query;

namespace MongoDB.EntityFrameworkCore.Query.NativeTranslation;

/// <summary>
/// The structure of a projected element leaf over a cross-document collection, as nav-expansion lowers it:
/// <c>ToList(Where(DbSet&lt;T&gt;, correlation) [.Where(f)] [.OrderBy(k).ThenBy(k)])</c> or the same chain under
/// <c>FirstOrDefault</c> (a predicate argument is hoisted into a <c>Where</c> by nav-expansion).
/// </summary>
internal sealed class ReferencedElementShape
{
    /// <summary>Whether the leaf is <c>FirstOrDefault</c> (one element or <see langword="null"/>) rather than <c>ToList</c>.</summary>
    public required bool IsFirst { get; init; }

    /// <summary>The query root of the subquery's entity type.</summary>
    public required EntityQueryRootExpression Root { get; init; }

    /// <summary>The <c>Where</c> directly over <see cref="Root"/>: the correlation with the outer entity.</summary>
    public required LambdaExpression Correlation { get; init; }

    /// <summary>The uncorrelated element filters, innermost first. Moving one ahead of the ordering does not change the result.</summary>
    public required IReadOnlyList<LambdaExpression> Filters { get; init; }

    /// <summary>The ordering keys, primary first.</summary>
    public required IReadOnlyList<(LambdaExpression Key, bool Ascending)> Sorts { get; init; }

    /// <summary>
    /// The element selector of <c>Select(o =&gt; o.Total).ToList()</c>, or <see langword="null"/> for a list of the entities themselves.
    /// Only a <c>ToList</c> carries one: a scalar <c>FirstOrDefault().Member</c> is the correlated-reducer leaf.
    /// </summary>
    public LambdaExpression? Selector { get; init; }

    /// <summary>
    /// What <see cref="Selector"/> does with the element it runs over. A selector that only reads mapped scalar properties of it can run over an element
    /// that is not the tracked instance, so the leaf reads the stored row (see <see cref="ElementSelectorKind.ScalarMembersOnly"/>).
    /// </summary>
    public ElementSelectorKind SelectorKind { get; init; }

    /// <summary>The <c>Skip</c> count applied after the ordering (a constant or a query parameter), or <see langword="null"/>.</summary>
    public Expression? Skip { get; init; }

    /// <summary>The <c>Take</c> count applied after the skip (a constant or a query parameter; a <c>ToList</c> only), or <see langword="null"/>.</summary>
    public Expression? Take { get; init; }
}

/// <summary>What the selector of an element leaf does with the element it runs over.</summary>
internal enum ElementSelectorKind
{
    /// <summary>There is no selector: the leaf is the element itself.</summary>
    None,

    /// <summary>
    /// Every use of the element is the read of one of its mapped scalar properties (<c>m.Method</c>, <c>m.Rank + 1</c>, <c>new { m.Method, m.Rank }</c>),
    /// so the selector's result depends only on the stored values it reads. It may run over an element materialized outside the change tracker: a
    /// relational provider reads such values from the columns it fetched, never from an instance the context already tracks.
    /// </summary>
    ScalarMembersOnly,

    /// <summary>
    /// The selector uses the element in any other way (passes it to a method, keeps it in the result, reads a navigation, an owned member, or a shadow
    /// property). It runs over the element as a tracking query materializes it: resolved against the change tracker, so on a tracked row it is the
    /// tracked instance with its unsaved changes, as for any entity a tracking query returns (EF Core's identity resolution never overwrites a tracked
    /// instance with what the query read).
    /// </summary>
    Other
}

/// <summary>
/// Recognizes <see cref="ReferencedElementShape"/>. Purely structural and side-effect free, so the emit side
/// (<see cref="NativeProjectionBinder"/>) and the read side (<c>MongoProjectionBindingExpressionVisitor</c>) can both call it; the
/// emit side alone decides admissibility and records the leaf on the lookup it staged.
/// </summary>
internal static class NativeReferencedElementMatcher
{
    internal static bool TryMatch(Expression leaf, [NotNullWhen(true)] out ReferencedElementShape? shape)
    {
        shape = null;

        bool isFirst;
        Expression source;
        switch (leaf)
        {
            case MethodCallExpression
            {
                Method: { Name: nameof(Enumerable.ToList), DeclaringType: var toListDeclaring },
                Arguments: [var toListSource]
            } when toListDeclaring == typeof(Enumerable):
                isFirst = false;
                source = toListSource;
                break;

            case MethodCallExpression
            {
                Method: { Name: nameof(Queryable.FirstOrDefault), DeclaringType: var firstDeclaring },
                Arguments: [var firstSource]
            } when firstDeclaring == typeof(Queryable):
                isFirst = true;
                source = firstSource;
                break;

            default:
                return false;
        }

        // `Select(o => o.Total).ToList()`: the selector is applied to the materialized entities. An identity selector (what a ThenInclude
        // leaves behind) is none.
        LambdaExpression? selector = null;
        if (!isFirst
            && source is MethodCallExpression
            {
                Method: { Name: nameof(Queryable.Select), DeclaringType: var selectDeclaring },
                Arguments: [var selectSource, var selectorArgument]
            }
            && selectDeclaring == typeof(Queryable)
            && selectorArgument is UnaryExpression { NodeType: ExpressionType.Quote } or LambdaExpression
            && selectorArgument.UnwrapLambdaFromQuote() is { Parameters.Count: 1 } selectLambda)
        {
            source = selectSource;
            if (selectLambda.Body != selectLambda.Parameters[0])
                selector = selectLambda;
        }

        // Paging, outermost: `OrderBy(..).Skip(1).Take(2).ToList()`, each count a constant or a query parameter. A Where above it would filter
        // the page, not the group, and is declined by the loop below (it meets Skip/Take where it expects a filter or an ordering).
        Expression? take = null;
        Expression? skip = null;
        if (!isFirst && TryPeelPaging(ref source, nameof(Queryable.Take), out var takeCount))
            take = takeCount;

        if (TryPeelPaging(ref source, nameof(Queryable.Skip), out var skipCount))
            skip = skipCount;

        // A constant Take keeps a positive count and a constant Skip is not negative; a parameter's value is checked per execution, where
        // zero is an empty list and a negative count throws, as in LINQ.
        if (take is ConstantExpression { Value: int constantTake and <= 0 }
            || skip is ConstantExpression { Value: int constantSkip and < 0 })
        {
            return false;
        }

        var wheres = new List<LambdaExpression>();
        var sorts = new List<(LambdaExpression Key, bool Ascending)>();
        var primarySorts = 0;
        var previousWasWhere = false;
        var current = source;

        while (current is not EntityQueryRootExpression)
        {
            // Only the operators below take a lambda second argument; Concat/Union/Except/... take a query, which must not be unwrapped as one.
            if (current is not MethodCallExpression
                {
                    Method: { DeclaringType: var declaring, Name: nameof(Queryable.Where) or nameof(Queryable.OrderBy)
                        or nameof(Queryable.OrderByDescending) or nameof(Queryable.ThenBy) or nameof(Queryable.ThenByDescending) } method
                } call
                || declaring != typeof(Queryable)
                || call.Arguments is not [var next, var lambdaArgument]
                || lambdaArgument is not (UnaryExpression { NodeType: ExpressionType.Quote } or LambdaExpression)
                || lambdaArgument.UnwrapLambdaFromQuote() is not { Parameters.Count: 1 } lambda)
            {
                return false;
            }

            switch (method.Name)
            {
                case nameof(Queryable.Where):
                    wheres.Add(lambda);
                    previousWasWhere = true;
                    break;
                case nameof(Queryable.OrderBy):
                    primarySorts++;
                    sorts.Add((lambda, true));
                    previousWasWhere = false;
                    break;
                case nameof(Queryable.OrderByDescending):
                    primarySorts++;
                    sorts.Add((lambda, false));
                    previousWasWhere = false;
                    break;
                case nameof(Queryable.ThenBy):
                    sorts.Add((lambda, true));
                    previousWasWhere = false;
                    break;
                case nameof(Queryable.ThenByDescending):
                    sorts.Add((lambda, false));
                    previousWasWhere = false;
                    break;
                default:
                    // Select, Skip, Take, Distinct, ...: not an element leaf.
                    return false;
            }

            current = next;
        }

        // The correlation is the Where the subquery starts with; a second OrderBy would re-sort from scratch.
        if (!previousWasWhere || wheres.Count == 0 || primarySorts > 1)
            return false;

        // Collected outermost first.
        sorts.Reverse();
        wheres.Reverse();

        shape = new ReferencedElementShape
        {
            IsFirst = isFirst,
            Root = (EntityQueryRootExpression)current,
            Correlation = wheres[0],
            Filters = wheres.Skip(1).ToList(),
            Sorts = sorts,
            Selector = selector,
            SelectorKind = ClassifySelector(selector, ((EntityQueryRootExpression)current).EntityType),
            Skip = skip,
            Take = take
        };
        return true;
    }

    /// <summary>
    /// Classifies an element selector: the read side materializes the elements of a <see cref="ElementSelectorKind.ScalarMembersOnly"/> selector outside
    /// the change tracker, so the leaf returns the stored values it reads, as a relational provider returns the columns it fetched. It decides only how
    /// the elements are built, never whether the query translates, so a selector of the other kind is not refused: it sees the tracked instance.
    /// </summary>
    internal static ElementSelectorKind ClassifySelector(LambdaExpression? selector, IEntityType elementType)
    {
        if (selector is null)
        {
            return ElementSelectorKind.None;
        }

        var checker = new ScalarMemberReadChecker(selector.Parameters[0], elementType);
        checker.Visit(selector.Body);
        return checker.OnlyScalarMembers ? ElementSelectorKind.ScalarMembersOnly : ElementSelectorKind.Other;
    }

    private sealed class ScalarMemberReadChecker(ParameterExpression element, IEntityType elementType) : ExpressionVisitor
    {
        public bool OnlyScalarMembers { get; private set; } = true;

        protected override Expression VisitMember(MemberExpression node)
        {
            if (node.Expression == element)
            {
                // A navigation and an owned member are not mapped scalar CLR properties of the element. (A shadow property has no CLR member: it is
                // read through EF.Property, which passes the element as an argument and so is not a member read.)
                if (elementType.FindProperty(node.Member) is null)
                {
                    OnlyScalarMembers = false;
                }

                return node;
            }

            return base.VisitMember(node);
        }

        // Any use of the element other than as the receiver of a member read above.
        protected override Expression VisitParameter(ParameterExpression node)
        {
            if (node == element)
            {
                OnlyScalarMembers = false;
            }

            return node;
        }
    }

    private static bool TryPeelPaging(ref Expression source, string methodName, [NotNullWhen(true)] out Expression? count)
    {
        count = null;

        if (source is MethodCallExpression
            {
                Method: { DeclaringType: var declaring } method,
                Arguments: [var inner, var argument]
            }
            && declaring == typeof(Queryable)
            && method.Name == methodName
            && (argument is ConstantExpression { Value: int } || NativeQueryParameter.TryGetQueryParameterName(argument, out _)))
        {
            source = inner;
            count = argument;
            return true;
        }

        return false;
    }
}
