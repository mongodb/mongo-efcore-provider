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
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Query;
using MongoDB.EntityFrameworkCore.Query.Expressions;

namespace MongoDB.EntityFrameworkCore.Query.NativeTranslation;

/// <summary>
/// Populates <see cref="MongoSelectDefinition.Cardinality"/> for reducer and scalar-aggregate terminal operators; a
/// <see langword="false"/> return from <see cref="NativeSlotPopulator.PopulateNativeSlots"/>'s call marks the query non-native.
/// </summary>
internal static class NativeCardinalityBinder
{
    /// <summary>Synthesizes a native <c>$limit</c> (1 for First*, 2 for Single* so "more than one" stays detectable); EF's base cardinality reduction applies the First/Single throws.</summary>
    internal static bool TryBindReducer(MongoQueryExpression mongoQ, MongoReducerKind kind, Type resultType)
    {
        var select = mongoQ.Select;

        // A reducer after a finalized GroupBy(key).Select(anon) must fall back: the $limit would truncate the grouped rows. Exempt: a set-op-only
        // terminal ($limit goes into TrailingOps) and a projected Distinct ($limit routes into PostGroupOps via ActiveOps, as in TryBindAggregate).
        var isPostDistinctReducer = select.IsProjectedDistinctOutput;

        if (select.HasTerminalOperator && !select.IsSetOpTerminalOnly && !isPostDistinctReducer)
            return false;

        // A reducer after a confirmed two-sided join must fall back: its $limit lands in PipelineOps, before the join's $lookup/$unwind, so First()
        // would limit to the first outer row and drop it if it has no match (scalar aggregates are safe). Exempt: every join row-count-preserving
        // (a left-outer reference-navigation $lookup), whose $unwind neither drops nor multiplies rows, so a $limit before it equals one after.
        if (select.HasConfirmedJoinLookup && !mongoQ.AreAllJoinsRowCountPreserving())
            return false;

        // No HasLimit guard: consecutive $limits narrow monotonically (Take(3).First() emits [$limit 3, $limit 1]).

        // Last/LastOrDefault: with a prior sort, flip it and reuse the First path. Without one, mark MongoCardinality.UnorderedLastRow, rendered as
        // $group{_id:null,_last:{$last:"$$ROOT"}} + $replaceRoot. That collapses the whole input so must run after any $lookup, and has no slot
        // beside a projected Distinct's PostGroupOps, so that combination declines.
        var isUnorderedLast = kind is MongoReducerKind.Last or MongoReducerKind.LastOrDefault
            && !select.TryFlipTrailingSortDirection();

        if (isUnorderedLast && isPostDistinctReducer)
            return false;

        var cardinality = MongoCardinality.ForReducer(kind, resultType, isUnorderedLast);

        if (!isUnorderedLast)
        {
            var limit = kind is MongoReducerKind.Single or MongoReducerKind.SingleOrDefault ? 2 : 1;
            select.AppendLimit(new MongoConstantExpression(limit, forSerialization: null));
        }

        // Cardinality and Grouping are normally exclusive; a post-Distinct reducer is the sanctioned exception (see TryBindAggregate).
        if (isPostDistinctReducer)
            select.SetGroupedTerminalAggregate(select.Grouping!, cardinality, postGroupPredicate: null);
        else
            select.Cardinality = cardinality;
        return true;
    }

    /// <summary>
    /// The single server-computed value a preceding bare scalar <c>Select</c> projected (<c>Select(o =&gt; o.OrderID * 2)</c>) when
    /// <paramref name="sourceShaper"/> reads exactly that value back with no client-side computation on top; otherwise <see langword="null"/>.
    /// A selector-less terminal (<c>Sum()</c>/<c>Min()</c>/<c>Contains(item)</c>) reduces this value.
    /// </summary>
    /// <remarks>
    /// The shaper check rejects client evaluation (it leaves a non-<see cref="ProjectionBindingExpression"/> node). The string-sequence leaf
    /// ERASES its call from the shaper (registered as one projection member, <see cref="MongoSelectDefinition.HasStringSequenceProjectionLeaf"/>),
    /// so it is excluded by flag. The alias is deliberately NOT checked: a bare member keeps its document-path alias, only a computed leaf takes
    /// <see cref="NativeProjectionBinder.SyntheticBareProjectionAlias"/>. A one-member DTO projection has a single projection too, but a construction shaper.
    /// </remarks>
    internal static MongoProjection? TryGetBareServerValueProjection(MongoQueryExpression mongoQ, Expression sourceShaper)
    {
        var select = mongoQ.Select;
        if (select.Grouping != null
            || select.HasTerminalOperator
            || select.HasStringSequenceProjectionLeaf
            || select.Projection is not [var projection])
        {
            return null;
        }

        while (sourceShaper is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked } convert)
            sourceShaper = convert.Operand;

        return sourceShaper is ProjectionBindingExpression ? projection : null;
    }

    /// <summary>
    /// Binds a terminal <c>source.Contains(item)</c> as <c>source.Any(x =&gt; x == item)</c>: over a bare scalar-field <c>Select</c> as an equality
    /// <c>$match</c> on that field, or over a whole-entity source via ordinary entity-equality translation. <see langword="false"/> for any
    /// other shape (computed or joined projection, client-wrapped shaper).
    /// </summary>
    internal static bool TryBindContains(MongoQueryExpression mongoQ, Expression sourceShaper, Expression item)
    {
        var select = mongoQ.Select;

        if (TryGetBareServerValueProjection(mongoQ, sourceShaper) is { } bareSource)
        {
            // Joins.Count == 0: a joined field would be matched in PipelineOps, BEFORE its $lookup. An ARRAY-typed field is excluded too: a {field: value}
            // match also matches element-wise (`Select(r => r.Tags).Contains(null)` would match a Tags array CONTAINING a null), whereas LINQ compares whole arrays.
            if (mongoQ.Joins.Count != 0
                || bareSource.Expression is not MongoFieldExpression field
                || IsArrayTyped(field.Property.ClrType)
                || !TryTranslateContainsItem(item, field.Property, out var itemNode))
            {
                return false;
            }

            if (!TryBindAggregate(mongoQ, MongoAggregateOperator.Any, selector: null, predicate: null, typeof(bool)))
                return false;

            // Committed only after TryBindAggregate succeeded (no mutate-then-decline); appends at the TAIL, so an earlier Take/Skip still runs first.
            select.AddPredicateConjunct(new MongoBinaryExpression(MongoBinaryOperator.Equal, field, itemNode));
            return true;
        }

        // Joins.Count == 0 / !HasConfirmedJoinLookup: a whole-entity source reached THROUGH a navigation or join (`Select(e => e.Manager).Contains(emp)`)
        // keeps Route == WholeEntity and the root CLR type (self-referencing navigation) but its elements are the JOINED entities; translating
        // `e == item` against the root would answer "is item any root row?".
        var elementType = sourceShaper.Type;
        if (select.Route != NativeRoute.WholeEntity
            || mongoQ.Joins.Count != 0
            || select.HasConfirmedJoinLookup
            || select.HasClientWrappedWholeEntityShaper
            || !mongoQ.CollectionExpression.EntityType.ClrType.IsAssignableFrom(elementType)
            || !elementType.IsAssignableFrom(item.Type))
        {
            return false;
        }

        var element = Expression.Parameter(elementType, "e");
        var comparand = item.Type == elementType ? item : Expression.Convert(item, elementType);
        var predicate = Expression.Lambda(Expression.Equal(element, comparand), element);
        return TryBindAggregate(mongoQ, MongoAggregateOperator.Any, selector: null, predicate, typeof(bool));
    }

    private static bool IsArrayTyped(Type type)
        => type != typeof(string) && type != typeof(byte[]) && typeof(System.Collections.IEnumerable).IsAssignableFrom(type);

    private static bool TryTranslateContainsItem(
        Expression item, IProperty property, [NotNullWhen(true)] out MongoExpression? node)
    {
        node = NativeQueryParameter.TranslateConstantOrParameter(MongoExpressionTranslator.Unwrap(item), property);
        return node != null;
    }

    /// <summary>
    /// Binds a scalar aggregate terminal (Count/LongCount/Any/All/Sum/Min/Max/Average) to <see cref="MongoSelectDefinition.Cardinality"/>;
    /// <see langword="false"/> for a shape outside the native acceptance set (e.g. a computed selector).
    /// </summary>
    internal static bool TryBindAggregate(
        MongoQueryExpression mongoQ,
        MongoAggregateOperator op,
        LambdaExpression? selector,
        LambdaExpression? predicate,
        Type resultType,
        MongoProjection? bareSourceProjection = null)
    {
        var select = mongoQ.Select;

        // Aggregate directly on a bare GroupBy(key). Checked before the HasTerminalOperator guard, which would always decline it (TranslateGroupBy
        // sets IsGroupBy eagerly); a false return falls through to that guard.
        if (select.PendingGroupKey != null && select.Grouping == null
            && NativeGroupByBinder.TryBindGroupTerminalAggregate(mongoQ, op, predicate, resultType))
        {
            return true;
        }

        // Aggregate directly on a projected Distinct(), checked before the guard for the same reason (TranslateDistinct finalizes eagerly).
        if (select.IsDistinct && select.Cardinality == null
            && NativeGroupByBinder.TryBindDistinctTerminalAggregate(mongoQ, op, selector, resultType))
        {
            return true;
        }

        // An aggregate after a finalized GroupBy(key).Select(anon) must otherwise fall back: Cardinality would flip Route to ScalarAggregate while
        // the lowerer still emits [$group, $project] with no terminal stage (scalar shaper throws KeyNotFoundException). Set-op-only terminal exempt.
        // Carve-out: after a projected Distinct the lowerer emits PostGroupOps then the terminal stage, so Count/LongCount/Any/All are safe, as is a
        // selector-bearing Sum/Min/Max/Average (resolved via DistinctAliasScope). The selector-less form is TryBindDistinctTerminalAggregate's case;
        // requiring a selector keeps the two exclusive.
        var isPostDistinctAggregate = select.IsProjectedDistinctOutput && select.Cardinality == null
            && IsPostGroupAggregateShape(op, selector);

        // Same carve-out after GroupBy(key).Select(aggregate). A GroupBy nested on a projected Distinct is excluded (MongoSelectLowerer handles it via PriorGrouping).
        var isPostGroupBySelectAggregate = select.IsKeyedGroupOutput && select.Cardinality == null
            && IsPostGroupAggregateShape(op, selector);

        // A selector-less Min()/Max() over the single scalar a preceding GroupBy(key).Select(aggregate) projected (parameterless overloads require
        // IComparable, so always one member). Sum/Average and the Distinct variant are out of scope.
        var isPostGroupBySelectlessMinMax = select.IsKeyedGroupOutput
            && select.Cardinality == null && selector == null
            && op is MongoAggregateOperator.Min or MongoAggregateOperator.Max
            && select.Projection.Count == 1;

        var isPostGroupTerminalAggregate =
            isPostDistinctAggregate || isPostGroupBySelectAggregate || isPostGroupBySelectlessMinMax;

        if (select.HasTerminalOperator && !select.IsSetOpTerminalOnly && !isPostGroupTerminalAggregate)
            return false;

        // A predicate after a keyed GroupBy.Select records into ActiveOps, which lower after this grouping's flatten only when
        // IsFinalizedKeyedGroupOutput holds; over a nested GroupBy or set op it would run ahead of the $group (GroupBy.Select.GroupBy.Select.All(pred)
        // answered wrongly). Predicate-free and selector-only forms are unaffected: the terminal stage follows every op.
        if (isPostGroupBySelectAggregate && (op is MongoAggregateOperator.All || predicate != null)
            && !select.IsFinalizedKeyedGroupOutput)
            return false;

        // predicate is null for selector aggregates and bare Any()/Count(); SelfParam is then unused.
        var translator = new MongoExpressionTranslator(mongoQ.CollectionExpression.EntityType, predicate?.Parameters[0]);

        // Post-group aggregates resolve against the preceding stage's flattened output, never the entity. After a projected Distinct the aliases are its
        // key-part names (DistinctAliasScope); after a keyed GroupBy.Select they are the Select's member names, which may shadow a key-part name with
        // a different value, so only the projection is consulted (ProjectedAliasScope). With neither predicate nor selector the translator is unused.
        if (isPostDistinctAggregate)
            translator.DistinctAliasScope = select.Grouping;
        else if (isPostGroupBySelectAggregate && (predicate ?? selector)?.Parameters[0] is { } aliasParameter)
            translator.ProjectedAliasScope = new MongoProjectedAliasScope(aliasParameter, select.Projection);

        MongoExpression? operand = null;
        List<LookupExpression> referencedLookups = [];
        List<LookupExpression> referencedStamps = [];
        List<(LookupExpression Lookup, MongoExpressionTranslator.ReferencedUse Use)> referencedUses = [];
        if (op is MongoAggregateOperator.Sum or MongoAggregateOperator.Min
               or MongoAggregateOperator.Max or MongoAggregateOperator.Average)
        {
            if (isPostGroupBySelectlessMinMax)
            {
                var flattened = select.Projection[0];
                operand = new MongoElementRefExpression(flattened.Alias, flattened.Expression.Type);
            }
            else if (selector is null && bareSourceProjection is { } bareSource)
            {
                // The $group reduces the STORED value, so a value-converted/non-default-represented leaf must decline ($sum ignores a string-stored int, $max
                // compares it lexicographically), as TryTranslateValue does for a selector.
                if (!MongoExpressionTranslator.AllFieldsDefaultSerialized(bareSource.Expression))
                    return false;

                // Selector-less Sum()/Min()/Max()/Average() over a bare scalar Select: reduce its $project output field. Marked from the same lookup the
                // read side uses (incl. projected set-op operands), so the null-behind-non-nullable guard below sees the flag through the reference.
                operand = new MongoElementRefExpression(
                    bareSource.Alias, bareSource.Expression.Type,
                    throwsOnNull: select.FindThrowOnNullProjection(bareSource.Alias) is not null);
            }
            // TryTranslateValue accepts member access, widening/nullable Converts and numeric arithmetic and rejects anything not value-preserving.
            else if (selector is null)
                return false;
            else if (!translator.TryTranslateValue(selector.Body, out operand))
            {
                // A value-converted / represented field TryTranslateValue declines still reduces correctly when its stored value preserves the CLR answer.
                if (translator.TryTranslateStoredAggregateField(selector.Body, op, out var storedField))
                {
                    operand = storedField;
                }
                else if (isPostGroupTerminalAggregate
                         || !NativeReferencedCollectionBinder.TryTranslateAggregateOperand(
                             mongoQ, selector.Parameters[0], selector.Body, out operand, out referencedLookups, out referencedStamps, out referencedUses))
                {
                    // Neither a stored field nor an aggregate over a cross-document collection (`c.Orders.Sum(o => o.Id)`): a correlated
                    // method call or another shape the translator has no arm for — fall back.
                    return false;
                }
            }

            // Min/Max reduce the stored value, so an operand whose server ordering differs from the CLR one (a string-stored TimeSpan) declines (NativeAggregateReadBack).
            if (op is MongoAggregateOperator.Min or MongoAggregateOperator.Max
                && NativeAggregateReadBack.FindOperandProperty(select, operand) is { } orderedProperty
                && !NativeAggregateReadBack.HasFaithfulServerOrdering(orderedProperty))
                return false;

            // A non-nullable Min/Max/Average of a Length/IndexOf over a possibly-null string reduces all-null rows to null, read back as 0 where EF throws,
            // as for grouped accumulators; Sum skips null like EF's SUM. An operand reading a flagged upstream alias carries the flag on its element
            // reference (MongoElementRefExpression.ThrowsOnNull), so this one check covers it.
            if (op is not MongoAggregateOperator.Sum
                && MongoAggregationExpressionRenderer.ReadsNullAsDefault(resultType, operand))
                return false;
        }

        // Injecting a predicate $match is safe after Take/Skip: it appends to the tail, so Take(n).All(pred) evaluates pred over the first n rows only.
        if (op is MongoAggregateOperator.All)
        {
            // All(pred) = no row fails pred: $match the complement. Built by MongoExpressionNegator over the translated tree (Expression.Not over the
            // LINQ body would yield an unrenderable MongoUnaryExpression), which also lets De Morgan handle and/or.
            if (predicate is null)
                return false;

            if (!translator.TryTranslate(predicate.Body, out var predicateNode))
                return false;

            // The query-dialect negator declines a bare-accumulator-alias comparison, so post-group aggregates fall back to
            // NativeGroupByBinder.TryNegateGroupComparison; row-level predicates use TryNegate only (All_with_a_field_to_field_predicate_still_falls_back).
            if (!MongoExpressionNegator.TryNegate(predicateNode, out var negatedNode)
                && !(isPostGroupTerminalAggregate
                     && NativeGroupByBinder.TryNegateGroupComparison(predicateNode, out negatedNode)))
                return false; // no exact complement — decline, so the query falls back to driver-LINQ

            select.AddPredicateConjunct(negatedNode);
        }
        else if (predicate != null)
        {
            // Count(pred)/Any(pred) are normally rewritten to Where(pred) + op; handled defensively.
            if (!translator.TryTranslate(predicate.Body, out var predNode))
                return false;

            select.AddPredicateConjunct(predNode);
        }

        // A presence-only aggregate after a join chain has no Select between the joins and the aggregate (nav-expansion adds one only when row shape
        // is needed), so TranslateSelect's confirming arms never run; confirm here. Placed just before success so a later decline can't leave
        // HasConfirmedJoinLookup set on a query that falls back.
        if (!select.HasConfirmedJoinLookup
            && NativeJoinScopeGate.TryAdmitSingleEligibleNativeJoinScope(mongoQ, out _))
        {
            NativeJoinScopeProjectionBinder.ConfirmEntireChain(mongoQ, select.JoinScope!);
        }

        // Staged by the operand's translation and committed only here, past every decline above.
        NativeReferencedCollectionBinder.CommitStaged(mongoQ, referencedLookups, referencedStamps, referencedUses);

        var cardinality = CreateAggregateCardinality(op, operand, resultType);

        // Cardinality and Grouping are normally exclusive; post-group aggregates are the exception. postGroupPredicate is null because any predicate
        // built above went into PostGroupOps via AddPredicateConjunct, not the single-slot HAVING field.
        if (isPostGroupTerminalAggregate)
            select.SetGroupedTerminalAggregate(select.Grouping!, cardinality, postGroupPredicate: null);
        else
            select.Cardinality = cardinality;
        return true;
    }

    // Operators a post-group terminal can run over the grouped output: Count/LongCount/Any/All, or Sum/Min/Max/Average with a selector.
    private static bool IsPostGroupAggregateShape(MongoAggregateOperator op, LambdaExpression? selector)
        => op is MongoAggregateOperator.Count or MongoAggregateOperator.LongCount
               or MongoAggregateOperator.Any or MongoAggregateOperator.All
           || (op is MongoAggregateOperator.Sum or MongoAggregateOperator.Min
               or MongoAggregateOperator.Max or MongoAggregateOperator.Average && selector != null);

    /// <summary>The <see cref="MongoCardinality"/> of a scalar aggregate: empty-input behaviour (<see cref="BuildEmptyBehavior"/>) and, for <c>Any</c>/<c>All</c>, presence-only reading.</summary>
    internal static MongoCardinality CreateAggregateCardinality(
        MongoAggregateOperator op, MongoExpression? operand, Type resultType)
    {
        BuildEmptyBehavior(op, resultType, out var emptyValue, out var emptyBehavior);

        var presenceOnly = op is MongoAggregateOperator.Any or MongoAggregateOperator.All;
        object? presentValue = op switch
        {
            MongoAggregateOperator.Any => true,
            MongoAggregateOperator.All => false,
            _ => null
        };

        return MongoCardinality.ForAggregate(op, operand, emptyBehavior, emptyValue, resultType, presenceOnly, presentValue);
    }

    /// <summary>Maps each aggregate's empty-input semantics to the BCL LINQ contract.</summary>
    internal static void BuildEmptyBehavior(
        MongoAggregateOperator op, Type resultType, out object? emptyValue, out MongoEmptyAggregateBehavior behavior)
    {
        emptyValue = null;
        switch (op)
        {
            case MongoAggregateOperator.Count:
                emptyValue = 0;
                behavior = MongoEmptyAggregateBehavior.DefaultValue;
                break;
            case MongoAggregateOperator.LongCount:
                emptyValue = 0L;
                behavior = MongoEmptyAggregateBehavior.DefaultValue;
                break;
            case MongoAggregateOperator.Any:
                emptyValue = false;
                behavior = MongoEmptyAggregateBehavior.DefaultValue;
                break;
            case MongoAggregateOperator.All:
                emptyValue = true;
                behavior = MongoEmptyAggregateBehavior.DefaultValue;
                break;
            case MongoAggregateOperator.Sum:
                // Sum over empty is a typed 0, even for nullable numeric result types.
                emptyValue = TypedZero(resultType);
                behavior = MongoEmptyAggregateBehavior.DefaultValue;
                break;
            case MongoAggregateOperator.Min:
            case MongoAggregateOperator.Max:
            case MongoAggregateOperator.Average:
                behavior = Nullable.GetUnderlyingType(resultType) != null
                    ? MongoEmptyAggregateBehavior.ReturnNull
                    : MongoEmptyAggregateBehavior.Throw;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(op));
        }
    }

    private static object TypedZero(Type resultType)
    {
        var t = Nullable.GetUnderlyingType(resultType) ?? resultType;
        return Convert.ChangeType(0, t);
    }
}
