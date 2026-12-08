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
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Query;
using MongoDB.EntityFrameworkCore.Serializers;

namespace MongoDB.EntityFrameworkCore.Query.Visitors;

/// <summary>
/// Rejects <see cref="DateTime"/> query values whose kind is not <see cref="DateTimeKind.Utc"/> unless
/// <c>AllowNonUtcDateTimes()</c> is set (EF-491).
/// </summary>
/// <remarks>
/// The field serializers handed to driver LINQ are the driver's own, because driver LINQ requires both operands of a
/// comparison, conditional or coalesce to have equal serializers, and gives computed values such as <c>AddDays</c> plain
/// driver serializers. So a non-Utc value cannot be caught when it is serialized; it is caught here instead, where it enters
/// the translated tree: every constant, every query parameter value (the parameter is replaced by a constant here), and
/// every expression that driver LINQ evaluates on the client because it references nothing from the documents (for
/// example <c>new DateTime(2008, 10, 24)</c> or <c>DateTime.Now</c>, which EF Core leaves in the tree; a
/// <see cref="DateTime"/> value of such an expression is evaluated here and sent as a constant in its place); such an
/// expression whose value cannot be a <see cref="DateTime"/>, such as <c>DateTime.Now.Year</c>, sends no
/// <see cref="DateTime"/>, so nothing inside it is checked. Each element of a sequence of <see cref="DateTime"/> (a
/// <c>Contains</c> list) is checked too. The rule itself is <see cref="UtcDateTimeSerializer.Validate"/>; with
/// <c>AllowNonUtcDateTimes()</c> nothing is checked.
/// <para>
/// A value compared directly with a property (<c>==</c>, <c>!=</c>, <c>&lt;</c>, <c>&lt;=</c>, <c>&gt;</c>, <c>&gt;=</c>,
/// <c>Equals</c>, or as an element of a <c>Contains</c> list) is serialized by the driver with that property's serializer,
/// as a write of the property would be. So it gets the property's treatment: the message names the property, a
/// <see cref="DateTimeKind.Local"/> value is accepted for a property configured with
/// <c>HasDateTimeKind(DateTimeKind.Local)</c>, and for a property with a value converter the converted value is checked
/// (only for a property whose model CLR type is <see cref="DateTime"/>, and only when the converter's provider type is
/// <see cref="DateTime"/>; a property of another type whose converter produces a <see cref="DateTime"/> is not covered).
/// Anywhere else (next to a computed value, as the receiver of a method, in a
/// projection, conditional or coalesce) the value must be <see cref="DateTimeKind.Utc"/>.
/// </para>
/// </remarks>
internal sealed partial class MongoEFToLinqTranslatingExpressionVisitor
{
    // The value nodes (see GetDateTimeValueNode) of the comparison being visited, and the property each is compared
    // with. Keyed by reference and popped after the comparison, because EF reuses one parameter node wherever the same
    // captured variable appears.
    private readonly Dictionary<Expression, ComparedProperty> _dateTimeValueContexts = new(ReferenceEqualityComparer.Instance);

    // The parameter of each lambda passed to a sequence method visited so far, and the sequence it ranges over, so that the
    // entity type a parameter stands for can be found from the navigation the query goes through: one CLR type may be owned
    // in several places, each configured differently.
    private readonly Dictionary<ParameterExpression, Expression> _lambdaParameterSources = new();

    // The method calls being visited, innermost on top, with null for a lambda being visited inside one; and the constant or
    // query parameter being visited as an argument of the innermost call, with the type of the method parameter it is passed
    // as. Tracked per occurrence, not per node: EF Core uses one node for every use of the same captured variable, which may
    // also be the receiver of an instance method elsewhere in the query.
    private readonly Stack<Expression?> _visitedCalls = new();
    private (Expression Node, Type ParameterType)? _valueArgument;

    /// <summary>
    /// The property a value is compared with. <see cref="Named"/> is <see langword="false"/> when the property stands for every
    /// entity type sharing its CLR type, because which one the query reads could not be found; they are then all configured
    /// alike, and the message names none of them.
    /// </summary>
    private readonly record struct ComparedProperty(IReadOnlyProperty Property, bool Named);

    // Values compared with DateTimeOffset.DateTime/.Date: an Unspecified value there is taken as the same wall-clock value,
    // with no time zone conversion (EF-473, see AsUtcWallClockConstant), so only Local needs rejecting.
    private readonly HashSet<Expression> _wallClockValues = new(ReferenceEqualityComparer.Instance);

    // Whether the driver evaluates a node depends on nothing but the node, so it is found once per node: Visit asks for every
    // node in turn, which without this would walk a deep tree (a long && or || chain) again at every level.
    private readonly Dictionary<Expression, bool> _driverEvaluatedNodes = new(ReferenceEqualityComparer.Instance);

    // IsQueryParameter as a delegate, for DriverEvaluationFinder; created once per visitor.
    private Func<Expression, bool>? _isQueryParameter;

    private bool ValidatesDateTimes => !_bsonSerializerFactory.AllowNonUtcDateTimes;

    /// <summary>
    /// Records the property each value operand of <paramref name="first"/> and <paramref name="second"/> is compared with,
    /// for the duration of <paramref name="visit"/>.
    /// </summary>
    private T WithDateTimeValueContext<T>(Expression first, Expression second, Func<T> visit)
    {
        if (!ValidatesDateTimes)
        {
            return visit();
        }

        List<(Expression Value, ComparedProperty? Previous)>? pushed = null;
        Push(first, second);
        Push(second, first);

        try
        {
            return visit();
        }
        finally
        {
            if (pushed != null)
            {
                for (var i = pushed.Count - 1; i >= 0; i--)
                {
                    var (value, previous) = pushed[i];
                    if (previous is not { } previousProperty)
                    {
                        _dateTimeValueContexts.Remove(value);
                    }
                    else
                    {
                        _dateTimeValueContexts[value] = previousProperty;
                    }
                }
            }
        }

        void Push(Expression valueOperand, Expression otherOperand)
        {
            if (GetDateTimeValueNode(valueOperand) is not { } value
                || !CanHoldDateTimes(value.Type)
                || FindComparedDateTimeProperty(otherOperand) is not { } property)
            {
                return;
            }

            pushed ??= new(2);
            pushed.Add((value, _dateTimeValueContexts.TryGetValue(value, out var previous) ? previous : null));
            _dateTimeValueContexts[value] = property;
        }
    }

    /// <summary>
    /// Marks the value side of a comparison with a <c>DateTimeOffset</c> wall-clock member for the duration of
    /// <paramref name="visit"/>.
    /// </summary>
    private T WithWallClockValue<T>(Expression valueOperand, Func<T> visit)
    {
        // A constant or a query parameter becomes a constant here, and so does a value the driver would evaluate (Visit
        // evaluates it and sends the constant in its place), so AsUtcWallClockConstant relabels all three alike. Anything else
        // reads the documents and is not a value.
        if (!ValidatesDateTimes
            || GetDateTimeValueNode(valueOperand) is not { } value
            || !_wallClockValues.Add(value))
        {
            return visit();
        }

        try
        {
            return visit();
        }
        finally
        {
            _wallClockValues.Remove(value);
        }
    }

    /// <summary>
    /// <see langword="true"/> (only when validating) for an operand that the driver evaluates on the client because it reads
    /// nothing from the documents, such as <c>DateTimeOffset.UtcNow.DateTime</c>: it is a value, even when it is a
    /// <c>DateTimeOffset</c> wall-clock member, and is sent as a constant (see <see cref="Visit"/>).
    /// </summary>
    private bool IsEvaluatedDateTimeValue(Expression operand)
        => ValidatesDateTimes && !_insideEvaluatedDateTimeValue && IsDriverEvaluatedDateTimeValue(operand.RemoveConvert());

    /// <summary>
    /// The node validated for a value operand: a constant, a query parameter, or an expression the driver evaluates on the
    /// client (see <see cref="IsDriverEvaluatedDateTimeValue"/>), possibly under conversions; <see langword="null"/> for
    /// anything else.
    /// </summary>
    private Expression? GetDateTimeValueNode(Expression operand)
    {
        operand = operand.RemoveConvert();
        return operand is ConstantExpression || IsQueryParameter(operand) || IsDriverEvaluatedDateTimeValue(operand)
            ? operand
            : null;
    }

    // Set while visiting the inside of an expression that the driver evaluates as a whole, so that its parts (for example the
    // Local DateTime.Now in DateTime.Now.ToUniversalTime() or in DateTime.Now.Year) are not validated on their own: Visit
    // validates the value of such an expression when it is a DateTime, and nothing when it cannot be one.
    private bool _insideEvaluatedDateTimeValue;

    /// <inheritdoc />
    public override Expression? Visit(Expression? expression)
    {
        if (expression == null
            || _insideEvaluatedDateTimeValue
            || !ValidatesDateTimes)
        {
            return VisitCore(expression);
        }

        var outerValueArgument = _valueArgument;
        var scope = expression as MethodCallExpression ?? (expression is LambdaExpression ? expression : null);
        if (scope is MethodCallExpression call)
        {
            RecordLambdaParameterSources(call);
        }
        else if (FindValueArgument(expression) is { } valueArgument)
        {
            _valueArgument = valueArgument;
        }

        if (scope != null)
        {
            _visitedCalls.Push(scope is MethodCallExpression ? scope : null);
        }

        try
        {
            if (IsDriverEvaluatedDateTimeValue(expression))
            {
                var evaluated = TryEvaluateDriverEvaluatedValue(expression, out var value);
                ValidateDateTimeValue(expression, value, out _);

                // Send the value checked, rather than leave the driver to evaluate the expression again: code in it then runs
                // once per execution, and the value sent is the value checked. The constant is not visited: it was checked
                // above, against the property it is compared with, which VisitConstant would not know. Sequences are left to
                // the driver.
                if (evaluated && expression.Type.UnwrapNullableType() == typeof(DateTime))
                {
                    return Expression.Constant(value, expression.Type);
                }
            }
            else if (!IsDriverEvaluatedNonDateTimeValue(expression))
            {
                return VisitCore(expression);
            }

            _insideEvaluatedDateTimeValue = true;
            try
            {
                return VisitCore(expression);
            }
            finally
            {
                _insideEvaluatedDateTimeValue = false;
            }
        }
        finally
        {
            if (scope != null)
            {
                _visitedCalls.Pop();
            }

            _valueArgument = outerValueArgument;
        }
    }

    /// <summary>
    /// <see langword="true"/> for a <see cref="DateTime"/> (or nullable, or sequence of) expression, other than a constant or a
    /// query parameter, that references nothing from the documents, such as <c>new DateTime(2008, 10, 24)</c> or
    /// <c>DateTime.Now</c> (which EF Core leaves in the tree): driver LINQ evaluates such an expression on the client and
    /// serializes its value, as it does a constant.
    /// </summary>
    private bool IsDriverEvaluatedDateTimeValue(Expression expression)
        => expression is not (ConstantExpression or UnaryExpression or ParameterExpression)
           && !IsQueryParameter(expression)
           && expression.Type != typeof(object)
           && !typeof(IQueryable).IsAssignableFrom(expression.Type)
           && CanHoldDateTimes(expression.Type)
           && DriverEvaluationFinder.CanBeEvaluated(expression, _driverEvaluatedNodes, _isQueryParameter ??= IsQueryParameter);

    /// <summary>
    /// <see langword="true"/> for an expression, other than a constant or a query parameter, that references nothing from the
    /// documents and whose value cannot be or contain a <see cref="DateTime"/>, such as <c>DateTime.Now.Year</c>,
    /// <c>DateTime.Now - start</c> or <c>DateTime.Now &gt; start</c>: driver LINQ evaluates it on the client and sends only
    /// that value, so no <see cref="DateTime"/> inside it is sent.
    /// </summary>
    private bool IsDriverEvaluatedNonDateTimeValue(Expression expression)
        => expression is not (ConstantExpression or ParameterExpression or LambdaExpression)
           && !IsQueryParameter(expression)
           && CannotHoldDateTimes(expression.Type)
           && DriverEvaluationFinder.CanBeEvaluated(expression, _driverEvaluatedNodes, _isQueryParameter ??= IsQueryParameter);

    // Types the driver never serializes as a DateTime. Anything else (object, an interface DateTime implements, a sequence,
    // or a class, struct or anonymous type that may have a DateTime member) is not assumed to be free of DateTimes.
    private static bool CannotHoldDateTimes(Type type)
    {
        type = type.UnwrapNullableType();
        return type.IsPrimitive
               || type.IsEnum
               || type == typeof(string)
               || type == typeof(decimal)
               || type == typeof(Guid)
               || type == typeof(TimeSpan)
               || type == typeof(DateOnly)
               || type == typeof(TimeOnly)
               || type == typeof(DateTimeOffset);
    }

    private bool TryEvaluateDriverEvaluatedValue(Expression expression, out object? value)
    {
        var body = new QueryParameterValueInliner(_queryContext).Visit(expression);
        try
        {
            value = Expression.Lambda<Func<object?>>(Expression.Convert(body, typeof(object))).Compile(preferInterpretation: true)();
            return true;
        }
        catch
        {
            // Left in the tree: the driver evaluates it again, and reports any failure itself.
            value = null;
            return false;
        }
    }

    /// <summary>
    /// Mirrors what the driver's partial evaluator evaluates on the client: anything that references no lambda parameter,
    /// no EF Core query node, and none of the driver's server-side methods.
    /// </summary>
    private sealed class DriverEvaluationFinder(Dictionary<Expression, bool> results, Func<Expression, bool> isQueryParameter)
        : System.Linq.Expressions.ExpressionVisitor
    {
        private bool _canBeEvaluated = true;

        /// <summary>
        /// Whether the driver evaluates <paramref name="expression"/> on the client; <paramref name="results"/> holds what is
        /// already known for each node, and gets the result for every node this visits to the end.
        /// </summary>
        public static bool CanBeEvaluated(
            Expression expression, Dictionary<Expression, bool> results, Func<Expression, bool> isQueryParameter)
        {
            if (results.TryGetValue(expression, out var known))
            {
                return known;
            }

            var finder = new DriverEvaluationFinder(results, isQueryParameter);
            finder.Visit(expression);
            return finder._canBeEvaluated;
        }

        public override Expression? Visit(Expression? node)
        {
            if (node == null || !_canBeEvaluated)
            {
                return node;
            }

            if (results.TryGetValue(node, out var known))
            {
                _canBeEvaluated = known;
                return node;
            }

            // _canBeEvaluated was true on entry, so afterwards it says whether anything inside the node cannot be evaluated.
            base.Visit(node);
            results[node] = _canBeEvaluated;
            return node;
        }

        protected override Expression VisitParameter(ParameterExpression node)
        {
            if (!isQueryParameter(node))
            {
                _canBeEvaluated = false;
            }

            return node;
        }

        protected override Expression VisitLambda<T>(Expression<T> node)
        {
            _canBeEvaluated = false;
            return node;
        }

        protected override Expression VisitConstant(ConstantExpression node)
        {
            if (node.Value is IQueryable)
            {
                _canBeEvaluated = false;
            }

            return node;
        }

        protected override Expression VisitExtension(Expression node)
        {
            if (!isQueryParameter(node))
            {
                _canBeEvaluated = false;
            }

            return node;
        }

        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            var declaringType = node.Method.DeclaringType;
            if (declaringType == typeof(EF)
                || declaringType == typeof(Queryable)
                || declaringType == typeof(DbFunctionsExtensions)
                || IsDriverOrProviderType(declaringType))
            {
                _canBeEvaluated = false;
                return node;
            }

            return base.VisitMethodCall(node);
        }

        // The driver refuses to evaluate only calls on five of its own helper classes (DateTimeExtensions, LinqExtensions,
        // MongoEnumerable, Mql, StringExtensions) and AsQueryable. Every type in the driver's and in this provider's
        // assemblies is refused here, which is at least that cautious; a method in any other assembly is evaluated by the
        // driver, whatever its namespace, so it is evaluable here.
        private static bool IsDriverOrProviderType(Type? declaringType)
            => declaringType != null
               && (declaringType.Assembly == typeof(MongoDB.Driver.Mql).Assembly
                   || declaringType.Assembly == typeof(MongoEFToLinqTranslatingExpressionVisitor).Assembly);
    }

    /// <summary>
    /// Replaces query parameters with their values, so that an expression the driver evaluates can be evaluated here.
    /// </summary>
    private sealed class QueryParameterValueInliner(QueryContext queryContext) : System.Linq.Expressions.ExpressionVisitor
    {
#if EF8 || EF9
        protected override Expression VisitParameter(ParameterExpression node)
            => node.Name?.StartsWith(QueryCompilationContext.QueryParameterPrefix, StringComparison.Ordinal) == true
               && queryContext.ParameterValues.TryGetValue(node.Name, out var value)
                ? Expression.Constant(value, node.Type)
                : node;
#else
        protected override Expression VisitExtension(Expression node)
            => node is QueryParameterExpression parameter
                ? Expression.Constant(queryContext.Parameters[parameter.Name], parameter.Type)
                : base.VisitExtension(node);
#endif
    }

    private static bool CanHoldDateTimes(Type type)
        => type == typeof(object)
           || type.UnwrapNullableType() == typeof(DateTime)
           || typeof(IEnumerable<DateTime>).IsAssignableFrom(type)
           || typeof(IEnumerable<DateTime?>).IsAssignableFrom(type);

    // On EF Core 8 and 9 a query parameter is a ParameterExpression named "__..."; a lambda parameter can have such a name too,
    // so the name must also be one of this execution's parameter values.
    private bool IsQueryParameter(Expression expression)
#if EF8 || EF9
        => expression is ParameterExpression { Name: { } name }
           && name.StartsWith(QueryCompilationContext.QueryParameterPrefix, StringComparison.Ordinal)
           && _queryContext.ParameterValues.ContainsKey(name);
#else
        => expression is QueryParameterExpression;
#endif

    /// <summary>
    /// The <see cref="DateTime"/> property that <paramref name="operand"/> reads (a member access, including owned, or an
    /// <c>EF.Property</c> call, including shadow; possibly converted or through <c>Nullable.Value</c>), or <see langword="null"/>.
    /// The property's entity type is the one the query navigates to (see <see cref="FindNavigatedEntityType"/>).
    /// </summary>
    private ComparedProperty? FindComparedDateTimeProperty(Expression operand)
    {
        operand = operand.RemoveConvert();
        if (operand is MemberExpression { Member.Name: nameof(Nullable<DateTime>.Value), Expression: { } nullable }
            && Nullable.GetUnderlyingType(nullable.Type) != null)
        {
            operand = nullable.RemoveConvert();
        }

        var (source, name) = operand switch
        {
            MethodCallExpression call
                when call.Method.IsEFPropertyMethod() && call.Arguments[1] is ConstantExpression { Value: string propertyName }
                => (call.Arguments[0], propertyName),
            MemberExpression { Expression: { } memberSource } member => (memberSource, member.Member.Name),
            _ => (null, null)
        };

        if (source == null || name == null)
        {
            return null;
        }

        if (FindNavigatedEntityType(source) is { } entityType)
        {
            return entityType.FindProperty(name) is { } property && IsDateTimeProperty(property)
                ? new ComparedProperty(property, Named: true)
                : null;
        }

        // Several entity types share the CLR type (an owned type owned in several places) and which one the query reads could
        // not be found: the property gets their treatment only if they are all configured alike, and is not named.
        ComparedProperty? shared = null;
        foreach (var candidate in _queryContext.Context.Model.GetEntityTypes())
        {
            if (candidate.ClrType != source.Type
                || candidate.FindProperty(name) is not { } property
                || !IsDateTimeProperty(property))
            {
                continue;
            }

            if (shared is not { } first)
            {
                shared = new ComparedProperty(property, Named: false);
            }
            else if (first.Property.GetDateTimeKind() != property.GetDateTimeKind()
                     || !ReferenceEquals(first.Property.FindTypeMapping()?.Converter, property.FindTypeMapping()?.Converter))
            {
                return null;
            }
        }

        return shared;

        static bool IsDateTimeProperty(IReadOnlyProperty property)
            => property.ClrType.UnwrapNullableType() == typeof(DateTime);
    }

    /// <summary>
    /// Records, for each lambda argument of <paramref name="call"/> whose first parameter ranges over the call's source sequence
    /// (as in <c>Where</c>, <c>Any</c> or <c>Select</c>), that the parameter stands for the elements of that sequence; and the
    /// same for the calls its source is built from, because a call can be rewritten before its source is visited (a
    /// <c>Select(...).Contains(...)</c> becomes an <c>Any</c> that reuses the <c>Select</c> lambda's parameter).
    /// </summary>
    private void RecordLambdaParameterSources(MethodCallExpression call)
    {
        for (MethodCallExpression? current = call; current != null; current = current.Arguments[0] as MethodCallExpression)
        {
            if (current.Object != null
                || current.Arguments.Count < 2
                || current.Arguments[0].Type.TryGetItemType() is not { } elementType)
            {
                return;
            }

            for (var i = 1; i < current.Arguments.Count; i++)
            {
                var argument = current.Arguments[i];
                var lambda = argument is UnaryExpression { NodeType: ExpressionType.Quote, Operand: LambdaExpression quoted }
                    ? quoted
                    : argument as LambdaExpression;
                if (lambda is { Parameters: [var parameter, ..] } && parameter.Type == elementType)
                {
                    _lambdaParameterSources[parameter] = current.Arguments[0];
                }
            }
        }
    }

    /// <summary>
    /// When <paramref name="expression"/> is a constant or query parameter (possibly converted) passed directly as an argument of
    /// the static method call being visited, that value and the type of the method parameter it is passed as; so that a
    /// sequence value can be sent as the list it was checked in even when its own type is one that a list cannot stand for (see
    /// <see cref="ValidateDateTimeValue"/>). Never the receiver of an instance method, whose type must stay.
    /// </summary>
    private (Expression Node, Type ParameterType)? FindValueArgument(Expression expression)
    {
        var node = expression.RemoveConvert();
        if (node is not ConstantExpression && !IsQueryParameter(node)
            || !_visitedCalls.TryPeek(out var top)
            || top is not MethodCallExpression { Object: null } call)
        {
            return null;
        }

        for (var i = 0; i < call.Arguments.Count; i++)
        {
            if (ReferenceEquals(call.Arguments[i], expression))
            {
                return (node, call.Method.GetParameters()[i].ParameterType);
            }
        }

        return null;
    }

    /// <summary>
    /// The entity type that <paramref name="expression"/> evaluates to: the one entity type with its CLR type, or, when several
    /// share it (an owned type owned in several places), the one found by following the navigations the expression goes
    /// through back to the query root; <see langword="null"/> if there is none or it cannot be found.
    /// </summary>
    private IReadOnlyEntityType? FindNavigatedEntityType(Expression expression)
    {
        if (FindOnlyEntityType(expression.Type, out var ambiguous) is { } only)
        {
            return only;
        }

        var unconverted = expression.RemoveConvert();
        if (!ambiguous || unconverted.Type != expression.Type)
        {
            return null;
        }

        return unconverted switch
        {
            EntityQueryRootExpression root => root.EntityType,
            ParameterExpression parameter when _lambdaParameterSources.TryGetValue(parameter, out var sequence)
                => FindSequenceElementEntityType(sequence),
            MemberExpression { Expression: { } owner } member => FindNavigationTarget(owner, member.Member.Name),
            MethodCallExpression call
                when call.Method.IsEFPropertyMethod() && call.Arguments[1] is ConstantExpression { Value: string name }
                => FindNavigationTarget(call.Arguments[0], name),
            _ => null
        };
    }

    /// <summary>
    /// The entity type of the elements of <paramref name="sequence"/>, found as for <see cref="FindNavigatedEntityType"/>.
    /// </summary>
    private IReadOnlyEntityType? FindSequenceElementEntityType(Expression sequence)
    {
        sequence = sequence.RemoveConvert();
        if (sequence.Type.TryGetItemType() is not { } elementType)
        {
            return null;
        }

        if (FindOnlyEntityType(elementType, out var ambiguous) is { } only)
        {
            return only;
        }

        if (!ambiguous)
        {
            return null;
        }

        return sequence switch
        {
            EntityQueryRootExpression root => root.EntityType,
            MaterializeCollectionNavigationExpression materialize => materialize.Navigation.TargetEntityType,
            MemberExpression { Expression: { } owner } member => FindNavigationTarget(owner, member.Member.Name),
            MethodCallExpression call
                when call.Method.IsEFPropertyMethod() && call.Arguments[1] is ConstantExpression { Value: string name }
                => FindNavigationTarget(call.Arguments[0], name),
            // An operator that keeps the elements of its sources, such as Where, OrderBy, Skip or AsQueryable, or Concat or Union
            // of two sequences: the sources must all have the same entity type.
            MethodCallExpression { Object: null, Arguments: [var source, ..] } call
                when (call.Method.DeclaringType == typeof(Enumerable) || call.Method.DeclaringType == typeof(Queryable))
                     && source.Type.TryGetItemType() == elementType
                => FindCommonElementEntityType(call, elementType),
            _ => null
        };
    }

    private IReadOnlyEntityType? FindCommonElementEntityType(MethodCallExpression call, Type elementType)
    {
        IReadOnlyEntityType? common = null;
        foreach (var argument in call.Arguments)
        {
            if (argument.Type.TryGetItemType() != elementType)
            {
                continue;
            }

            if (FindSequenceElementEntityType(argument) is not { } entityType
                || common != null && common != entityType)
            {
                return null;
            }

            common = entityType;
        }

        return common;
    }

    private IReadOnlyEntityType? FindNavigationTarget(Expression owner, string navigationName)
        => FindNavigatedEntityType(owner)?.FindNavigation(navigationName)?.TargetEntityType;

    /// <summary>
    /// The entity type whose CLR type is <paramref name="clrType"/> if there is exactly one; <paramref name="ambiguous"/> says
    /// whether there are several.
    /// </summary>
    private IReadOnlyEntityType? FindOnlyEntityType(Type clrType, out bool ambiguous)
    {
        IReadOnlyEntityType? found = null;
        foreach (var entityType in _queryContext.Context.Model.GetEntityTypes())
        {
            if (entityType.ClrType != clrType)
            {
                continue;
            }

            if (found != null)
            {
                ambiguous = true;
                return null;
            }

            found = entityType;
        }

        ambiguous = false;
        return found;
    }

    /// <summary>
    /// Validates a constant or query parameter value entering the translated tree: a <see cref="DateTime"/>, each element of
    /// a <see cref="DateTime"/> or <see cref="Nullable{DateTime}"/> sequence (a <c>Contains</c> list), or each
    /// <see cref="DateTime"/> element of a sequence declared of objects.
    /// </summary>
    /// <param name="node">The constant or query parameter.</param>
    /// <param name="value">Its value.</param>
    /// <param name="type">
    /// The type of the constant to send: <paramref name="node"/>'s type, or, when a list is sent in place of a sequence of
    /// another type, the type of the method parameter the sequence is passed as.
    /// </param>
    /// <returns>
    /// The value to send in place of <paramref name="value"/>: the value itself, or, for a sequence that is not a collection
    /// (such as an iterator, which may run code or yield its elements only once), the list it was enumerated into and which
    /// was checked, when that list can stand for <paramref name="node"/>'s type or for the method parameter it is passed as.
    /// </returns>
    private object? ValidateDateTimeValue(Expression node, object? value, out Type type)
    {
        type = node.Type;
        if (value == null || !ValidatesDateTimes || _insideEvaluatedDateTimeValue)
        {
            return value;
        }

        switch (value)
        {
            case DateTime dateTime:
                ValidateDateTime(node, dateTime);
                return value;
            case IQueryable:
                return value;
            case IEnumerable<DateTime> dateTimes:
                dateTimes = Materialize(dateTimes, ref type);
                foreach (var dateTime in dateTimes)
                {
                    ValidateDateTime(node, dateTime);
                }

                return dateTimes;
            case IEnumerable<DateTime?> dateTimes:
                dateTimes = Materialize(dateTimes, ref type);
                foreach (var dateTime in dateTimes)
                {
                    if (dateTime.HasValue)
                    {
                        ValidateDateTime(node, dateTime.Value);
                    }
                }

                return dateTimes;
            // A sequence declared of objects (an object[] used with Contains, for example) may hold DateTime values, which the
            // driver serializes as such.
            case IEnumerable<object?> objects when node.Type.TryGetItemType() == typeof(object):
                var materialized = Materialize(objects, ref type);
                foreach (var element in materialized)
                {
                    if (element is DateTime dateTime)
                    {
                        ValidateDateTime(node, dateTime);
                    }
                }

                return materialized;
            default:
                return value;
        }

        // A sequence of a type that a list can stand for neither as itself nor as the method parameter it is passed as (the
        // receiver of its own instance method, for example) is enumerated again by the driver.
        IEnumerable<T> Materialize<T>(IEnumerable<T> values, ref Type sentType)
        {
            if (values is ICollection<T> or IReadOnlyCollection<T>)
            {
                return values;
            }

            if (!sentType.IsAssignableFrom(typeof(List<T>)))
            {
                if (_valueArgument is not { } argument
                    || !ReferenceEquals(argument.Node, node)
                    || !argument.ParameterType.IsAssignableFrom(typeof(List<T>)))
                {
                    return values;
                }

                sentType = argument.ParameterType;
            }

            return values.ToList();
        }
    }

    private void ValidateDateTime(Expression node, DateTime value)
    {
        if (value.Kind == DateTimeKind.Unspecified && _wallClockValues.Contains(node))
        {
            return;
        }

        if (!_dateTimeValueContexts.TryGetValue(node, out var compared))
        {
            UtcDateTimeSerializer.Validate(value, allowLocal: false, propertyName: null);
            return;
        }

        var property = compared.Property;
        var propertyName = compared.Named ? UtcDateTimeSerializer.GetPropertyName(property) : null;
        if (property.FindTypeMapping()?.Converter is { } converter)
        {
            // As for a write: the driver serializes the converted value, which is only checked when it is a DateTime, and
            // the property's DateTimeKind configuration does not apply to it.
            if (converter.ProviderClrType.UnwrapNullableType() == typeof(DateTime)
                && converter.ConvertToProvider(value) is DateTime converted)
            {
                UtcDateTimeSerializer.Validate(converted, allowLocal: false, propertyName);
            }

            return;
        }

        UtcDateTimeSerializer.Validate(value, allowLocal: property.GetDateTimeKind() == DateTimeKind.Local, propertyName);
    }

    /// <inheritdoc />
    protected override Expression VisitConstant(ConstantExpression node)
    {
        var value = ValidateDateTimeValue(node, node.Value, out var type);
        return base.VisitConstant(ReferenceEquals(value, node.Value) ? node : Expression.Constant(value, type));
    }
}
