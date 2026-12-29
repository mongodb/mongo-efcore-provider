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
using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using MongoDB.EntityFrameworkCore.Query.Expressions;

namespace MongoDB.EntityFrameworkCore.Query.NativeTranslation;

/// <summary>
/// <see cref="MongoExpressionTranslator"/> — <c>(a - b).TotalDays</c>/<c>TotalHours</c>/<c>TotalMinutes</c>/
/// <c>TotalSeconds</c>/<c>TotalMilliseconds</c> over two <see cref="DateTime"/> values (EF-246). The server's
/// <c>$subtract</c> of two dates is their difference in milliseconds, so the total is that divided by the unit.
/// </summary>
/// <remarks>
/// A non-UTC operand that isn't a stored property follows the rule its spelling already has elsewhere: a literal
/// (<c>new DateTime(2020, 7, 1)</c>) is relabelled as UTC, like any date literal, so it matches C#'s tick arithmetic;
/// a captured variable is converted with <see cref="DateTime.ToUniversalTime"/> by its serializer, as in
/// <c>r.End == p</c>, so the difference is between instants. BSON dates hold milliseconds, so a parameter's
/// sub-millisecond ticks are dropped.
/// </remarks>
internal sealed partial class MongoExpressionTranslator
{
    private bool TryTranslateTimeSpanTotal(Expression node, [NotNullWhen(true)] out MongoExpression? result)
    {
        result = null;

        if (node is not MemberExpression { Expression: { } timeSpan } member
            || member.Member.DeclaringType != typeof(TimeSpan)
            || GetMillisecondsPerUnit(member.Member.Name) is not { } millisecondsPerUnit)
        {
            return false;
        }

        // A lifted (nullable) subtraction is read through .Value.
        if (timeSpan is MemberExpression { Member.Name: nameof(Nullable<TimeSpan>.Value), Expression: { } nullable }
            && nullable.Type == typeof(TimeSpan?))
        {
            timeSpan = nullable;
        }

        if (timeSpan is not BinaryExpression { NodeType: ExpressionType.Subtract } subtraction
            || subtraction.Left.Type.UnwrapNullableType() != typeof(DateTime)
            || subtraction.Right.Type.UnwrapNullableType() != typeof(DateTime))
        {
            return false;
        }

        var left = TranslateDateOperand(subtraction.Left);
        var right = left is null ? null : TranslateDateOperand(subtraction.Right);
        if (right is null)
            return false;

        // C# subtracts the stored ticks, ignoring the kind; for a Local-kind property the server subtracts UTC
        // instants, which differs across a DST change (EF-459).
        if (NativeDateTimeKindReadBack.ReferencesKindSensitiveProperty(left!)
            || NativeDateTimeKindReadBack.ReferencesKindSensitiveProperty(right))
        {
            return false;
        }

        var milliseconds = new MongoBinaryExpression(MongoBinaryOperator.Subtract, left!, right);
        var total = new MongoBinaryExpression(
            MongoBinaryOperator.Divide, milliseconds, new MongoConstantExpression(millisecondsPerUnit, forSerialization: null));

        // The arithmetic node takes its left operand's type (DateTime); the total is a double.
        result = new MongoConvertExpression(total, typeof(double));
        return true;
    }

    // A literal such as `new DateTime(1997, 1, 1)` can arrive un-evaluated when the other operand is a field.
    private MongoExpression? TranslateDateOperand(Expression operand)
        => TranslateOperand(operand) ?? (TryEvaluateClosedSubtree(operand, out var constant) ? constant : null);

    private static double? GetMillisecondsPerUnit(string memberName)
        => memberName switch
        {
            nameof(TimeSpan.TotalDays) => TimeSpan.FromDays(1).TotalMilliseconds,
            nameof(TimeSpan.TotalHours) => TimeSpan.FromHours(1).TotalMilliseconds,
            nameof(TimeSpan.TotalMinutes) => TimeSpan.FromMinutes(1).TotalMilliseconds,
            nameof(TimeSpan.TotalSeconds) => TimeSpan.FromSeconds(1).TotalMilliseconds,
            nameof(TimeSpan.TotalMilliseconds) => 1d,
            _ => null
        };
}
