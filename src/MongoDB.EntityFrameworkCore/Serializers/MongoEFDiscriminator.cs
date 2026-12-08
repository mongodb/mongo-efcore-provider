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
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using MongoDB.Bson;
using MongoDB.Bson.IO;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Conventions;

namespace MongoDB.EntityFrameworkCore.Serializers;

/// <summary>
/// Provides a bridge between EF Core and the MongoDB C# driver for handling discriminator values.
/// </summary>
/// <param name="entityType">The <see cref="IReadOnlyEntityType"/> entity that forms part of the hierarchy.</param>
internal class MongoEFDiscriminator(IReadOnlyEntityType entityType) :
    IScalarDiscriminatorConvention
{
    private readonly IReadOnlyModel _model = entityType.Model;
    private readonly IReadOnlyProperty? _discriminatorProperty = entityType.FindDiscriminatorProperty();

    public Type GetActualType(IBsonReader bsonReader, Type nominalType)
        => throw new NotImplementedException($"Attempted to resolve type discriminator for '{nominalType.ShortDisplayName()}'.");

    public BsonValue GetDiscriminator(Type nominalType, Type actualType)
    {
        var actualEntityType = _model.FindEntityType(actualType)
                              ?? throw new InvalidOperationException($"Entity type '{actualType.ShortDisplayName()}' not found in model.");
        return SerializeDiscriminatorValue(actualEntityType.GetDiscriminatorValue());
    }

    public BsonValue[] GetDiscriminatorsForTypeAndSubTypes(Type type)
    {
        var entityType = _model.FindEntityType(type)
                         ?? throw new InvalidOperationException($"Entity type '{type.ShortDisplayName()}' not found in model.");
        return entityType.GetDerivedTypes().Prepend(entityType)
            .Select(d => SerializeDiscriminatorValue(d.GetDiscriminatorValue())).ToArray();
    }

    public string ElementName { get; } = entityType.FindDiscriminatorProperty()?.GetElementName() ?? "_t";

    // The discriminator is a normal IProperty, so its stored value has already been transformed by any
    // Mongo:BsonRepresentation or ValueConverter configured on it. Filters built from the raw discriminator
    // value must be transformed the same way, or they won't match what's actually stored in the discriminator element.
    private BsonValue SerializeDiscriminatorValue(object? value)
    {
        if (value == null || _discriminatorProperty == null)
        {
            return BsonValue.Create(value);
        }

        var serializer = BsonSerializerFactory.NonValidating.CreateTypeSerializer(_discriminatorProperty);

        var document = new BsonDocument();
        using var writer = new BsonDocumentWriter(document);
        writer.WriteStartDocument();
        writer.WriteName("v");
        serializer.Serialize(BsonSerializationContext.CreateRoot(writer), value);
        writer.WriteEndDocument();
        return document["v"];
    }
}
