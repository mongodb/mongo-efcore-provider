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


using System.Linq.Expressions;
using System.Reflection;
using Microsoft.EntityFrameworkCore.ChangeTracking.Internal;
using Microsoft.EntityFrameworkCore.Query;

namespace MongoDB.EntityFrameworkCore.Query.Visitors;

/// <summary>
/// Rewrites EF's generated materializers so that they can run while tracking is deferred or switched off, when there is no entry to return:
/// <c>StartTracking</c> becomes <see cref="MongoQueryContext.StartTrackingOrDefer"/>, which may return <see langword="null"/>, and
/// <c>instance = entry.Entity</c> (generated since EF Core 11.0.2) keeps the constructed instance when it did.
/// </summary>
/// <remarks>
/// The entry stays <see langword="null"/>, rather than being an untracked stand-in, because that is how <see cref="MongoIncludeFixups"/>
/// recognizes such an entity; and a stand-in would be an allocation per entity.
/// </remarks>
internal sealed class DeferrableTrackingExpressionVisitor : ExpressionVisitor
{
    private static readonly MethodInfo StartTrackingOrDeferMethod = typeof(MongoQueryContext).GetMethod(
        nameof(MongoQueryContext.StartTrackingOrDefer), BindingFlags.Instance | BindingFlags.NonPublic)!;

    protected override Expression VisitMethodCall(MethodCallExpression node)
        => node.Method.Name == nameof(QueryContext.StartTracking) && node.Method.DeclaringType == typeof(QueryContext)
            ? Expression.Call(
                Expression.Convert(Visit(node.Object!), typeof(MongoQueryContext)),
                StartTrackingOrDeferMethod,
                Visit(node.Arguments))
            : base.VisitMethodCall(node);

    protected override Expression VisitBinary(BinaryExpression node)
        => node is { NodeType: ExpressionType.Assign, Left: ParameterExpression instance }
           && (node.Right is UnaryExpression { NodeType: ExpressionType.Convert } convert ? convert.Operand : node.Right)
               is MemberExpression { Member.Name: nameof(InternalEntityEntry.Entity), Expression: ParameterExpression entry }
           && entry.Type == typeof(InternalEntityEntry)
            ? Expression.Assign(
                instance,
                Expression.Condition(
                    Expression.ReferenceEqual(entry, Expression.Constant(null, entry.Type)),
                    instance,
                    node.Right))
            : base.VisitBinary(node);
}
