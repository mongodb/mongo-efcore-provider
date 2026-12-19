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
using System.Collections.ObjectModel;
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore.Query;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using MongoDB.Driver.Linq;

namespace MongoDB.EntityFrameworkCore.Query;

/// <summary>
/// Internal use only.
/// A query ready to be executed by the MongoDB LINQ provider.
/// </summary>
/// <param name="Query">A LINQ query <see cref="Expression"/> compatible with the MongoDB LINQ provider.</param>
/// <param name="Cardinality">Whether many or a single result are expected (or enforced) as a <see cref="ResultCardinality"/>.</param>
/// <param name="Provider">The MongoDB V3 LINQ <see cref="IMongoQueryProvider"/> that will execute this query.</param>
/// <param name="CollectionNamespace">The <see cref="CollectionNamespace"/> this query will run against.</param>
/// <param name="AdditionalState">Any additional state gathered by query translation for use later.</param>
public record MongoExecutableQuery(
    Expression Query,
    ResultCardinality Cardinality,
    IMongoQueryProvider Provider,
    CollectionNamespace CollectionNamespace,
    ReadOnlyDictionary<string, object> AdditionalState)
{
    internal const string VectorQueryProperty = nameof(VectorQueryProperty);
    internal const string VectorQueryIndexName = nameof(VectorQueryIndexName);

    /// <summary>When set, the query is executed as this native aggregation pipeline instead of via the LINQ <see cref="Provider"/>.</summary>
    internal IReadOnlyList<BsonDocument>? NativePipeline { get; init; }

    /// <summary>
    /// The options for the aggregate command, or <see langword="null"/> for the defaults. Carries the query tags as the
    /// command's comment.
    /// </summary>
    internal AggregateOptions? AggregateOptions { get; init; }

    /// <summary>The session for native pipeline execution (the ambient transaction's session, if any).</summary>
    internal IClientSessionHandle? Session { get; init; }

    /// <summary>When true, native rows are constructed by the forward-only streaming reader as the driver deserializes them.</summary>
    internal bool Streaming { get; init; }

    /// <summary>
    /// The one-pass output serializer. When set (with <see cref="Streaming"/>), <c>MongoClientWrapper.Execute</c>
    /// passes it to <c>Aggregate</c> so each row is constructed directly into its entity during the driver's own
    /// deserialization; tracking and failures are deferred to the enumerator. Null for the non-streaming paths.
    /// </summary>
    internal IBsonSerializer? OutputSerializer { get; init; }
}
