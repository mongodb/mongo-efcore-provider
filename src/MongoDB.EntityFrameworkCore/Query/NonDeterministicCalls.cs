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
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;

namespace MongoDB.EntityFrameworkCore.Query;

/// <summary>
/// Recognizes calls whose value differs per invocation (<c>Random.Next*</c>, <c>Guid.NewGuid</c>, <c>Guid.CreateVersion7</c>,
/// <c>EF.Functions.Random</c>). A bulk update evaluates its setter values once per execution, so such a call would write a single
/// value to every matched document. <c>DateTime.Now</c>/<c>UtcNow</c> are deliberately not included: they are evaluated afresh on
/// every execution, which is what a caller reading the current time expects.
/// </summary>
internal static class NonDeterministicCalls
{
    public static bool IsNonDeterministic(MethodCallExpression call)
    {
        var method = call.Method;
        var declaring = method.DeclaringType;
        if (declaring == null)
        {
            return false;
        }

        if (typeof(Random).IsAssignableFrom(declaring))
        {
            return method.Name.StartsWith("Next", StringComparison.Ordinal);
        }

        // EF.Functions.Random() has no per-document client evaluation: the call would run once per execution.
        if (declaring == typeof(DbFunctionsExtensions))
        {
            return method.IsStatic && method.Name == nameof(DbFunctionsExtensions.Random);
        }

        return declaring == typeof(Guid) && method.IsStatic
            && (method.Name == nameof(Guid.NewGuid) || method.Name == "CreateVersion7");
    }

    /// <summary>The first call in <paramref name="node"/> for which <see cref="IsNonDeterministic"/> holds, or <see langword="null"/>.</summary>
    public static MethodCallExpression? FindFirst(Expression node)
    {
        var finder = new Finder();
        finder.Visit(node);
        return finder.First;
    }

    private sealed class Finder : ExpressionVisitor
    {
        public MethodCallExpression? First { get; private set; }

        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            if (IsNonDeterministic(node))
            {
                First ??= node;
                return node;
            }

            return base.VisitMethodCall(node);
        }
    }
}
