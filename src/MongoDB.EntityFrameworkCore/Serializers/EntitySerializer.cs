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
using System.Linq;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Conventions;
using MongoDB.EntityFrameworkCore.Extensions;

namespace MongoDB.EntityFrameworkCore.Serializers;

/// <summary>
/// Provides the interface between the EFCore <see cref="IReadOnlyEntityType"/> metadata
/// and the MongoDB LINQ provider's <see cref="IBsonDocumentSerializer"/> interface.
/// </summary>
/// <typeparam name="TValue">The underlying CLR type being handled by this serializer.</typeparam>
internal class EntitySerializer<TValue> :
    IBsonSerializer<TValue>,
    IBsonDocumentSerializer,
    IHasDiscriminatorConvention
{
    private readonly IReadOnlyEntityType _entityType;
    private readonly BsonSerializerFactory _bsonSerializerFactory;

    /// <summary>
    /// Create a new instance of <see cref="EntitySerializer{TValue}"/>.
    /// </summary>
    /// <param name="entityType">The <see cref="IReadOnlyEntityType"/> this serializer relates to in EF Core.</param>
    /// <param name="bsonSerializerFactory">The <see cref="BsonSerializerFactory"/> to obtain additional sub-serializers from.</param>
    public EntitySerializer(
        IReadOnlyEntityType entityType,
        BsonSerializerFactory bsonSerializerFactory)
    {
        ArgumentNullException.ThrowIfNull(entityType);
        ArgumentNullException.ThrowIfNull(bsonSerializerFactory);

        _entityType = entityType;
        _bsonSerializerFactory = bsonSerializerFactory;
        DiscriminatorConvention = new MongoEFDiscriminator(entityType);
    }

    /// <inheritdoc />
    public Type ValueType => typeof(TValue);

    /// <inheritdoc />
    public TValue Deserialize(BsonDeserializationContext context, BsonDeserializationArgs args)
        => throw new NotImplementedException();

    /// <inheritdoc />
    object? IBsonSerializer.Deserialize(BsonDeserializationContext context, BsonDeserializationArgs args)
        => Deserialize(context, args);

    /// <inheritdoc />
    public void Serialize(BsonSerializationContext context, BsonSerializationArgs args, TValue value)
    {
        if (value == null)
        {
            context.Writer.WriteNull();
            return;
        }

        // We do not support direct entity serialization right now because:
        //  - Matching owned entities by example or expression may mismatch because of unmapped fields/default values
        //    (we will likely configurable policy for this)
        //  - Matching root/entities with keys should be done by key fields, not by entity comparison
        //    (we will rewrite the expression tree to do this automatically in a future update)

        var storedKeyProperties = GetStoredKeyProperties();
        var uniqueness = storedKeyProperties.Any()
            ? string.Join(", ", storedKeyProperties.Select(p => "'" + p.Name + "'"))
            : "unique fields";

        throw new NotSupportedException($"Entity to entity comparison is not supported. Compare '{_entityType.DisplayName()
        }' entities by {uniqueness} instead.");
    }

    /// <inheritdoc />
    void IBsonSerializer.Serialize(BsonSerializationContext context, BsonSerializationArgs args, object value)
        => Serialize(context, args, (TValue)value);

    /// <inheritdoc />
    public bool TryGetMemberSerializationInfo(string memberName, out BsonSerializationInfo? serializationInfo)
    {
        var property = _entityType.FindProperty(memberName);
        if (property != null)
        {
            // Only the driver's LINQ translation calls this (queries, and the filters and update expressions of bulk
            // operations), so these are field serializers: the driver's own, never the validating DateTime serializer, because
            // driver LINQ requires both operands of a comparison to have equal serializers. Query constants and parameters are
            // validated by MongoEFToLinqTranslatingExpressionVisitor instead; writes use the validating serializers.
            serializationInfo = BsonSerializerFactory.NonValidating.GetPropertySerializationInfo(property);
            return true;
        }

        var navigation = _entityType.FindNavigation(memberName);
        if (navigation != null)
        {
            var serializer = _bsonSerializerFactory.GetNavigationSerializer(navigation);
            var entityType = navigation.TargetEntityType;
            var elementName = entityType.GetContainingElementName();
            if (elementName != null)
            {
                serializationInfo = new BsonSerializationInfo(elementName, serializer, entityType.ClrType);
                return true;
            }
        }

        serializationInfo = default;
        return false;
    }

    private IReadOnlyProperty[] GetStoredKeyProperties()
        => _entityType.FindPrimaryKey()?.Properties.Where(p => p.GetElementName() != "").ToArray() ?? [];

    public IDiscriminatorConvention DiscriminatorConvention { get; }
}
