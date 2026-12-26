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
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using MongoDB.Bson;
using MongoDB.Bson.IO;
using MongoDB.Bson.Serialization;
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.Metadata;
using MongoDB.EntityFrameworkCore.Serializers;
using MongoDB.EntityFrameworkCore.Storage;

namespace MongoDB.EntityFrameworkCore.Infrastructure;

/// <summary>
/// Generates MongoDB Queryable Encryption schemas for the EF Core models.
/// </summary>
public static class QueryableEncryptionSchemaGenerator
{
    /// <summary>
    /// Generate a dictionary of Queryable Encryption schemas for a given EF Core model.
    /// </summary>
    /// <param name="model">The EF Core <see cref="IModel"/>.</param>
    /// <returns>A <see cref="Dictionary{TKey,TValue}"/> containing Queryable Encryption schemas keyed by collection name.</returns>
    /// <exception cref="ArgumentNullException">If the <paramref name="model"/> is null.</exception>
    public static Dictionary<string, BsonDocument> GenerateSchemas(IReadOnlyModel model)
    {
        ArgumentNullException.ThrowIfNull(model);

        var schemas = new Dictionary<string, BsonDocument>();

        // Several entity types can share a collection, most commonly the types of an inheritance hierarchy.
        foreach (var collection in model.GetEntityTypes().Where(e => e.IsDocumentRoot()).GroupBy(e => e.GetCollectionName()))
        {
            var schema = GenerateSchema(collection.Key, collection);
            if (schema["fields"].AsBsonArray.Count > 0)
            {
                schemas.Add(collection.Key, schema);
            }
        }

        return schemas;
    }

    /// <summary>
    /// Generate a Queryable Encryption schema for the given collection.
    /// </summary>
    /// <param name="collectionName">The name of the collection to generate the schema for.</param>
    /// <param name="entityTypes">The <see cref="IReadOnlyEntityType"/>s stored at the root of the collection's documents.</param>
    /// <returns>The <see cref="BsonDocument"/> containing the Queryable Encryption schema.</returns>
    /// <exception cref="InvalidOperationException">If an element is encrypted differently by two of the entity types.</exception>
    internal static BsonDocument GenerateSchema(string collectionName, IEnumerable<IReadOnlyEntityType> entityTypes)
    {
        var fields = new BsonArray();
        var fieldsByPath = new Dictionary<string, BsonValue>();

        foreach (var entityType in entityTypes)
        {
            var entityTypeFields = new BsonArray();
            AddSchemaFields(entityType, entityTypeFields, "");

            foreach (var field in entityTypeFields)
            {
                // Inherited properties are seen once for every type in the hierarchy.
                var path = field["path"].AsString;
                if (fieldsByPath.TryAdd(path, field))
                {
                    fields.Add(field);
                }
                else if (fieldsByPath[path] != field)
                {
                    throw new InvalidOperationException(
                        $"Element '{path}' in collection '{collectionName}' has conflicting Queryable Encryption configurations." +
                        " Entity types sharing a collection must encrypt the same element in the same way.");
                }
            }
        }

        return new BsonDocument { { "fields", fields } };
    }

    private static void AddSchemaFields(IReadOnlyEntityType entityType, BsonArray fields, string prefix)
    {
        foreach (var property in entityType.GetProperties())
        {
            var encryptionQueryType = property.GetQueryableEncryptionType();
            if (encryptionQueryType != null)
            {
                var fieldSchema = GenerateSchemaField(property, prefix);
                fields.Add(BsonDocument.Create(fieldSchema));
            }
        }

        foreach (var navigation in entityType.GetNavigations())
        {
            // Only walk owner-to-dependent navigations. An owned type's dependent-to-principal
            // (WithOwner) navigation targets an owned owner when nested, which would recurse forever.
            if (navigation.IsOnDependent) continue;

            var targetEntityType = navigation.TargetEntityType;
            if (targetEntityType.IsOwned())
            {
                var navigationName = targetEntityType.GetContainingElementName();

                switch (navigation.ForeignKey.GetQueryableEncryptionType())
                {
                    case QueryableEncryptionType.Equality:
                    case QueryableEncryptionType.Range:
                        throw new NotSupportedException("Equality and Range queries are not supported for owned entities.");

                    case QueryableEncryptionType.NotQueryable:
                        var dataKeyId = navigation.ForeignKey.GetEncryptionDataKeyId();
                        var fieldSchema = new BsonDocument
                        {
                            {
                                "keyId", dataKeyId != null
                                    ? new BsonBinaryData(dataKeyId.Value, GuidRepresentation.Standard)
                                    : BsonNull.Value
                            },
                            { "path", prefix + navigationName },
                            { "bsonType", "object" }
                        };
                        AddSchemaFields(targetEntityType, fields, prefix + navigationName + ".");

                        fields.Add(BsonDocument.Create(fieldSchema));
                        break;

                    default:
                        AddSchemaFields(targetEntityType, fields, prefix + navigationName + ".");
                        break;
                }
            }
        }
    }

    private static BsonDocument GenerateSchemaField(IReadOnlyProperty property, string prefix)
    {
        var dataKeyId = property.GetEncryptionDataKeyId();
        var fieldSchema = new BsonDocument
        {
            { "keyId", dataKeyId != null ? new BsonBinaryData(dataKeyId.Value, GuidRepresentation.Standard) : BsonNull.Value },
            { "path", prefix + property.GetElementName() },
            { "bsonType", BsonTypeHelper.BsonTypeToString(BsonTypeHelper.GetBsonType(property)) }
        };

        var queryTypeAnnotation = property.GetQueryableEncryptionType();
        switch (queryTypeAnnotation)
        {
            case QueryableEncryptionType.NotQueryable:
                return fieldSchema;

            case QueryableEncryptionType.Equality:
                fieldSchema["queries"] = new BsonDocument { { "queryType", "equality" } };
                break;

            case QueryableEncryptionType.Range:
                fieldSchema["queries"] = GenerateRangeQuerySchema(property);
                break;
        }

        if (property.FindAnnotation(MongoAnnotationNames.QueryableEncryptionContention)?.Value is { } contention)
        {
            fieldSchema["queries"]["contention"] = BsonValue.Create(contention);
        }

        return fieldSchema;
    }

    private static BsonDocument GenerateRangeQuerySchema(IReadOnlyProperty property)
    {
        var rangeQuerySchema = new BsonDocument();

        using var writer = new BsonDocumentWriter(rangeQuerySchema);
        var context = BsonSerializationContext.CreateRoot(writer);
        var args = new BsonSerializationArgs();
        var propertyTypeSerializer = BsonSerializerFactory.CreateTypeSerializer(property);

        writer.WriteStartDocument();
        writer.WriteName("queryType");
        writer.WriteString("range");

        if (property.FindAnnotation(MongoAnnotationNames.QueryableEncryptionRangeMin)?.Value is { } rangeMin)
        {
            writer.WriteName("min");
            propertyTypeSerializer.Serialize(context, args, rangeMin);
        }

        if (property.FindAnnotation(MongoAnnotationNames.QueryableEncryptionRangeMax)?.Value is { } rangeMax)
        {
            writer.WriteName("max");
            propertyTypeSerializer.Serialize(context, args, rangeMax);
        }

        if (property.FindAnnotation(MongoAnnotationNames.QueryableEncryptionTrimFactor)?.Value is int trimFactor)
        {
            writer.WriteInt32("trimFactor", trimFactor);
        }

        if (property.FindAnnotation(MongoAnnotationNames.QueryableEncryptionSparsity)?.Value is int sparsity)
        {
            writer.WriteInt32("sparsity", sparsity);
        }

        if (property.FindAnnotation(MongoAnnotationNames.QueryableEncryptionPrecision)?.Value is int precision)
        {
            writer.WriteInt32("precision", precision);
        }

        writer.WriteEndDocument();

        return rangeQuerySchema;
    }
}
