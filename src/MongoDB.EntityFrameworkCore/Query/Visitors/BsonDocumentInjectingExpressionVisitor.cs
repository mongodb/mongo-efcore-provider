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
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore.Query;
using MongoDB.Bson;
using MongoDB.EntityFrameworkCore.Query.Expressions;

namespace MongoDB.EntityFrameworkCore.Query.Visitors;

internal sealed class BsonDocumentInjectingExpressionVisitor : ExpressionVisitor
{
    private int _currentEntityIndex;

    /// <summary>
    /// All BsonDocument/BsonArray variables created during injection.
    /// These are collected so they can also be declared at the lambda level,
    /// making them accessible across entity boundaries in join projections.
    /// </summary>
    public List<ParameterExpression> AllVariables { get; } = [];

    protected override Expression VisitExtension(Expression extensionExpression)
    {
        switch (extensionExpression)
        {
            case StructuralTypeShaperExpression shaperExpression:
                {
                    _currentEntityIndex++;

                    var valueBufferExpression = shaperExpression.ValueBufferExpression;

                    var bsonDocAccess = Expression.Variable(
                        typeof(BsonDocument),
                        "bsonDoc" + _currentEntityIndex);
                    var variables = new List<ParameterExpression> {bsonDocAccess};

                    AllVariables.Add(bsonDocAccess);

                    var expressions = new List<Expression>
                    {
                        Expression.Assign(
                            bsonDocAccess,
                            Expression.TypeAs(
                                valueBufferExpression,
                                typeof(BsonDocument))),
                        Expression.Condition(
                            Expression.Equal(bsonDocAccess, Expression.Constant(null, bsonDocAccess.Type)),
                            Expression.Constant(null, shaperExpression.Type),
                            shaperExpression)
                    };

                    return Expression.Block(
                        shaperExpression.Type,
                        variables,
                        expressions);
                }

            case CollectionShaperExpression collectionShaperExpression:
                {
                    _currentEntityIndex++;

                    var arrayVariable = Expression.Variable(typeof(BsonArray), "bsonArray" + _currentEntityIndex);
                    var variables = new List<ParameterExpression> {arrayVariable};

                    AllVariables.Add(arrayVariable);

                    // A missing/null array normalizes to an empty collection in
                    // MongoProjectionBindingRemovingExpressionVisitor's CollectionShaperExpression case, not here.
                    // Keep the Assign's right-hand side a UnaryExpression: that visitor's VisitBinary hard-casts it
                    // for BsonDocument/BsonArray-typed targets, so folding a coalesce in here throws
                    // InvalidCastException.
                    var expressions = new List<Expression>
                    {
                        Expression.Assign(
                            arrayVariable,
                            Expression.TypeAs(
                                collectionShaperExpression.Projection,
                                typeof(BsonArray))),
                        collectionShaperExpression.Update(
                            collectionShaperExpression.Projection,
                            VisitElementIncludes(collectionShaperExpression.InnerShaper))
                    };

                    return Expression.Block(
                        collectionShaperExpression.Type,
                        variables,
                        expressions);
                }
        }

        return base.VisitExtension(extensionExpression);
    }

    /// <summary>
    /// Visits the navigations included on a collection's element, so that an absent owned reference of the element reads null, as one of
    /// the query root does. The element's own shaper is left as it is: its document is the parameter of the lambda the elements are
    /// materialized in, not a variable assigned here.
    /// </summary>
    private Expression VisitElementIncludes(Expression elementShaper)
        => elementShaper is IncludeExpression include
            ? include.Update(VisitElementIncludes(include.EntityExpression), Visit(include.NavigationExpression))
            : elementShaper;
}
