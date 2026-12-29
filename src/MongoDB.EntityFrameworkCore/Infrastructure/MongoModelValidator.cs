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
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.EntityFrameworkCore.Diagnostics;
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.Metadata;
using MongoDB.EntityFrameworkCore.Storage;

namespace MongoDB.EntityFrameworkCore.Infrastructure;

/// <summary>
/// Ensures rules required by the MongoDB provider are checked and enforced for a given <see cref="IModel"/>.
/// </summary>
public class MongoModelValidator : ModelValidator
{
    private static readonly Type[] UnsupportedConstructorAttributes = [typeof(BsonConstructorAttribute)];
    private static readonly Type[] UnsupportedMethodAttributes = [typeof(BsonFactoryMethodAttribute)];

    private static readonly Type[] UnsupportedClassAttributes =
    [
        typeof(BsonDictionaryOptionsAttribute),
        typeof(BsonDiscriminatorAttribute),
        typeof(BsonFactoryMethodAttribute),
        typeof(BsonKnownTypesAttribute),
        typeof(BsonMemberMapAttributeUsageAttribute),
        typeof(BsonNoIdAttribute),
        typeof(BsonSerializationOptionsAttribute),
        typeof(BsonSerializerAttribute)
    ];

    /// <summary>
    /// Create a <see cref="MongoModelValidator"/>.
    /// </summary>
    /// <param name="dependencies">The <see cref="ModelValidatorDependencies"/> required by this validator.</param>
    public MongoModelValidator(ModelValidatorDependencies dependencies)
        : base(dependencies)
    {
    }

    /// <summary>
    /// Validate that the <paramref name="model"/> is correct and can be used by the
    /// MongoDB provider.
    /// </summary>
    /// <param name="model">The <see cref="IModel"/> to validate for correctness.</param>
    /// <param name="logger">A logger to receive validation diagnostic information.</param>
    public override void Validate(IModel model, IDiagnosticsLogger<DbLoggerCategory.Model.Validation> logger)
    {
        base.Validate(model, logger);

        ValidateNoTablePerType(model);
        ValidateNoComplexTypes(model);
        ValidateRowVersionTypes(model);
        ValidateMaximumOneRowVersionPerEntity(model);
        ValidateNoConcurrencyTokensOnOwnedEntities(model);
        ValidateNoUnsupportedAttributesOrAnnotations(model);
        ValidateElementNames(model);
        ValidateOwnedTypeMappingConsistency(model);
#if !EF11
        ValidateNoMutableKeys(model, logger);
#endif
        ValidatePrimaryKeys(model);
        ValidateQueryableEncryption(model, logger);
        ValidateIndexes(model, logger);
        ValidateSearchIndexes(model);
    }

    /// <summary>
    /// Validate that the configured MongoDB Atlas search index definitions are internally consistent.
    /// </summary>
    /// <param name="model">The <see cref="IModel"/> to validate.</param>
    /// <exception cref="InvalidOperationException">if a search index definition is not valid for MongoDB.</exception>
    private static void ValidateSearchIndexes(IModel model)
    {
        foreach (var entityType in model.GetEntityTypes().Where(e => e.IsDocumentRoot()))
        {
            var seenNames = new HashSet<string>(StringComparer.Ordinal);
            foreach (var searchIndex in entityType.GetSearchIndexDefinitions())
            {
                if (string.IsNullOrWhiteSpace(searchIndex.Name))
                {
                    throw new InvalidOperationException(
                        $"A search index on entity type '{entityType.DisplayName()}' has no name. Each search index must be given a name.");
                }

                if (!seenNames.Add(searchIndex.Name))
                {
                    throw new InvalidOperationException(
                        $"Entity type '{entityType.DisplayName()}' has multiple search indexes named '{searchIndex.Name}'. Search index names must be unique per entity type.");
                }
            }
        }
    }

    private void ValidateIndexes(IModel model, IDiagnosticsLogger<DbLoggerCategory.Model.Validation> logger)
    {
        foreach (var entityType in model.GetEntityTypes())
        {
            foreach (var index in entityType.GetDeclaredIndexes())
            {
                ValidateIndex(index, logger);
            }
        }

        ValidateVectorIndexNames(model);
    }

    // Creating a vector index is skipped when its name is already taken in the collection, so a second, different index
    // with the same name would silently never exist.
    private static void ValidateVectorIndexNames(IModel model)
    {
        var sharedNames = model.GetEntityTypes()
            .SelectMany(e => e.GetDeclaredIndexes())
            .Where(i => i.GetVectorIndexOptions().HasValue)
            .GroupBy(i => (
                Collection: i.DeclaringEntityType.GetDocumentRoot().GetCollectionName(),
                i.Name))
            .Where(g => g.Count() > 1);

        foreach (var group in sharedNames)
        {
            var definitions = group
                .Select(i => i.CreateVectorIndexDocument(i.GetVectorIndexOptions()!.Value).Definition)
                .Distinct();

            if (definitions.Count() > 1)
            {
                throw new InvalidOperationException(
                    $"The collection '{group.Key.Collection}' has more than one vector index named '{group.Key.Name}'. Vector index names must be unique within a collection.");
            }
        }
    }

    /// <summary>
    /// Validates the given index against MongoDB requirements.
    /// </summary>
    /// <param name="index">The <see cref="IIndex"/>.</param>
    /// <param name="logger">A logger to receive validation diagnostic information.</param>
    /// <exception cref="InvalidOperationException">if the index is not valid for MongoDB.</exception>
#if EF11
    // EF11's ModelValidator has its own ValidateIndex, which base.Validate still runs. This one is the provider's separate
    // MongoDB check, called from Validate below, so it deliberately hides rather than overrides.
    protected new virtual void ValidateIndex(IIndex index, IDiagnosticsLogger<DbLoggerCategory.Model.Validation> logger)
#else
    protected virtual void ValidateIndex(IIndex index, IDiagnosticsLogger<DbLoggerCategory.Model.Validation> logger)
#endif
    {
        var entityType = index.DeclaringEntityType;
        var indexOptions = index.GetVectorIndexOptions();
        if (indexOptions != null)
        {
            if (index.Properties.Count > 1)
            {
                throw new InvalidOperationException(
                    $"A vector index on '{entityType.DisplayName()}' is defined over properties '{string.Join(",", index.Properties.Select(e => e.Name))}'. Vector indexes can only target a single property.");
            }

            if (entityType.FindOwnership()?.IsUnique == false)
            {
                throw new InvalidOperationException(
                    $"The entity type '{entityType.DisplayName()}' cannot have a vector index because it is part of an nested collection.");
            }

            var quantization = indexOptions.Value.Quantization;
            if (quantization.HasValue && ((int)quantization.Value < 0 || (int)quantization.Value > 2))
            {
                throw new InvalidOperationException(
                    $"Vector quantization is set to '{quantization.Value}' which is not a valid value from the 'VectorQuantization' enum.'");
            }

            var similarity = indexOptions.Value.Similarity;
            if ((int)similarity < 0 || (int)similarity > 2)
            {
                throw new InvalidOperationException(
                    $"Vector similarity is set to '{similarity}' which is not a valid value from the 'VectorSimilarity' enum.'");
            }
        }
    }

    /// <summary>
    /// Validate that no complex properties are used, since complex types are not yet supported by the MongoDB provider.
    /// </summary>
    /// <param name="model">The <see cref="IModel"/> to validate for correctness.</param>
    /// <exception cref="NotSupportedException">When an entity type has a complex property.</exception>
    private static void ValidateNoComplexTypes(IModel model)
    {
        foreach (var entityType in model.GetEntityTypes())
        {
            var complexProperty = entityType.GetDeclaredComplexProperties().FirstOrDefault();
            if (complexProperty != null)
            {
                throw new NotSupportedException(
                    $"Property '{complexProperty.Name}' on entity type '{entityType.DisplayName()}' is a complex property of type '{
                        complexProperty.ComplexType.DisplayName()}'. Complex types are not currently supported by the MongoDB provider.");
            }
        }
    }

    /// <summary>
    /// Validate that every row version (<c>IsRowVersion()</c> or <c>[Timestamp]</c>) is of a type the provider generates values for.
    /// </summary>
    /// <remarks>
    /// EF represents a row version as a concurrency token with <c>ValueGenerated.OnAddOrUpdate</c>, and a property configured that way
    /// by hand is indistinguishable from one, so it is rejected too.
    /// The provider increments a row version on every write, which works for a non-nullable <c>int</c>, <c>uint</c>, <c>long</c> or
    /// <c>ulong</c>, and for a <c>byte[]</c> (an 8-byte big-endian counter, the shape used with SQL Server <c>rowversion</c>). Any other
    /// row version would never change, so its check in the update filter would always match and conflicting saves would succeed
    /// silently. Rather than give a false sense of optimistic-concurrency protection, the configuration is rejected.
    /// </remarks>
    /// <param name="model">The <see cref="IModel"/> to validate for correctness.</param>
    /// <exception cref="NotSupportedException">When a row version has a type the provider cannot generate values for.</exception>
    private static void ValidateRowVersionTypes(IModel model)
    {
        foreach (var entityType in model.GetEntityTypes())
        {
            var property = entityType.GetProperties().FirstOrDefault(RowVersion.IsUnsupportedRowVersion);
            if (property != null)
            {
                // A plain concurrency token is no way out on an owned entity: ValidateNoConcurrencyTokensOnOwnedEntities rejects it.
                var advice = entityType.IsDocumentRoot()
                    ? " Use one of those types, or use a plain IsConcurrencyToken (or [ConcurrencyCheck]) without IsRowVersion or" +
                      " ValueGeneratedOnAddOrUpdate and change the value yourself."
                    : " It also belongs to an owned entity, and concurrency tokens, including row versions, are only supported on the" +
                      " document-root entity, where they guard the whole document including its owned entities. Configure the row" +
                      " version on the document-root entity instead.";

                throw new NotSupportedException(
                    PropertyOnEntity(property) +
                    " is configured as a row version (IsRowVersion, [Timestamp], or a concurrency token with ValueGeneratedOnAddOrUpdate)" +
                    $" but has type '{property.ClrType.ShortDisplayName()}'." +
                    $" The MongoDB provider can only generate row versions for {RowVersion.SupportedTypeDescription}," +
                    " so any other type would never change and conflicting updates would not be detected." +
                    advice);
            }
        }
    }

    /// <summary>
    /// Validate that each entity has a maximum of one RowVersion.
    /// </summary>
    /// <param name="model">The <see cref="IModel"/> to validate for correctness.</param>
    /// <exception cref="NotSupportedException">When an entity type has more than one RowVersion.</exception>
    private static void ValidateMaximumOneRowVersionPerEntity(IModel model)
    {
        foreach (var entityType in model.GetEntityTypes())
        {
            var rowVersionProperties = entityType.GetProperties().Where(RowVersion.IsRowVersion).ToArray();
            if (rowVersionProperties.Length > 1)
            {
                var propertyNames = string.Join(", ", rowVersionProperties.Select(p => p.Name));
                throw new NotSupportedException(
                    $"Entity '{entityType.DisplayName()}' has multiple properties '{propertyNames
                    }' configured as row versions. Only one row version property per entity is supported.");
            }
        }
    }

    /// <summary>
    /// Validate that concurrency tokens are only configured on document-root entities.
    /// </summary>
    /// <param name="model">The <see cref="IModel"/> to validate for correctness.</param>
    /// <remarks>
    /// A concurrency token on an owned entity cannot be honored: updates operate on the whole
    /// document and the update filter is built only from the document-root entity's properties
    /// (see <c>MongoUpdate.WriteConcurrencyTokens</c>). Rather than silently ignore the token and
    /// give a false sense of optimistic-concurrency protection, the configuration is rejected.
    /// A concurrency token on the document-root entity guards the whole document, including any
    /// changes to its owned entities.
    /// </remarks>
    /// <exception cref="NotSupportedException">When a concurrency token is configured on an owned entity.</exception>
    private static void ValidateNoConcurrencyTokensOnOwnedEntities(IModel model)
    {
        foreach (var entityType in model.GetEntityTypes())
        {
            if (entityType.IsDocumentRoot()) continue;

            var concurrencyToken = entityType.GetProperties().FirstOrDefault(p => p.IsConcurrencyToken);
            if (concurrencyToken != null)
            {
                throw new NotSupportedException(
                    PropertyOnEntity(concurrencyToken) +
                    " is configured as a concurrency token, but it belongs to an owned entity." +
                    " Concurrency tokens are only supported on the document-root entity, where they" +
                    " guard the whole document including its owned entities.");
            }
        }
    }

    /// <summary>
    /// Validate that no unsupported attributes or annotations are applied anywhere on the entities.
    /// </summary>
    /// <param name="model">The <see cref="IModel"/> to validate for correctness.</param>
    /// <exception cref="NotSupportedException">When an unsupported attribute or annotation is encountered.</exception>
    private static void ValidateNoUnsupportedAttributesOrAnnotations(IModel model)
    {
        foreach (var entityType in model.GetEntityTypes())
        {
            ValidateNoUnsupportedClassAttributes(entityType);
            ValidateNoUnsupportedConstructorAttributes(entityType);
            ValidateNoUnsupportedMethodAttributes(entityType);
            ValidateNoUnsupportedPropertyAnnotations(entityType);
        }
    }

    /// <summary>
    /// Validate that no unsupported attributes are defined on the entity type.
    /// </summary>
    /// <param name="entityType">The <see cref="IReadOnlyTypeBase"/> being validated.</param>
    /// <exception cref="NotSupportedException">When an unsupported attribute is encountered on the type.</exception>
    private static void ValidateNoUnsupportedClassAttributes(IReadOnlyTypeBase entityType)
    {
        var unsupported = FindUndefinedAttribute(entityType.ClrType.GetCustomAttributes(), UnsupportedClassAttributes);
        if (unsupported == null) return;

        var attributeTypeName = unsupported.GetType().ShortDisplayName();
        throw new NotSupportedException($"Entity '{entityType.DisplayName()}' is annotated with unsupported attribute '{
            attributeTypeName}'.");
    }

    /// <summary>
    /// Validate that no unsupported attributes are defined on the constructors of an entity type.
    /// </summary>
    /// <param name="entityType">The <see cref="IReadOnlyTypeBase"/> being validated.</param>
    /// <exception cref="NotSupportedException">When an unsupported attribute is encountered on a constructor of the type.</exception>
    private static void ValidateNoUnsupportedConstructorAttributes(IReadOnlyTypeBase entityType)
    {
        foreach (var constructor in entityType.ClrType.GetConstructors())
        {
            var unsupported = FindUndefinedAttribute(constructor.GetCustomAttributes(), UnsupportedConstructorAttributes);
            if (unsupported == null) continue;

            var attributeTypeName = unsupported.GetType().ShortDisplayName();
            throw new NotSupportedException(
                $"Entity '{entityType.DisplayName()}' has a constructor annotated with unsupported attribute '{attributeTypeName
                }'.");
        }
    }

    /// <summary>
    /// Validate that no unsupported attributes are defined on the methods of an entity type.
    /// </summary>
    /// <param name="entityType">The <see cref="IReadOnlyTypeBase"/> being validated.</param>
    /// <exception cref="NotSupportedException">When an unsupported attribute is encountered on a method of the type.</exception>
    private static void ValidateNoUnsupportedMethodAttributes(IReadOnlyTypeBase entityType)
    {
        foreach (var method in entityType.ClrType.GetMethods())
        {
            var unsupported = FindUndefinedAttribute(method.GetCustomAttributes(), UnsupportedMethodAttributes);
            if (unsupported == null) continue;

            var attributeTypeName = unsupported.GetType().ShortDisplayName();
            throw new NotSupportedException(
                $"Method '{entityType.DisplayName()}.{method.Name}' is annotated with unsupported attribute '{attributeTypeName
                }'.");
        }
    }

    private static Attribute? FindUndefinedAttribute(IEnumerable<Attribute> attributes, Type[] unsupported)
        => attributes.FirstOrDefault(a => unsupported.Any(u => u == a.GetType() || a.GetType().IsSubclassOf(u)));

    /// <summary>
    /// Validate that no unsupported annotations are defined on the properties of an entity type.
    /// </summary>
    /// <param name="entityType">The <see cref="IReadOnlyTypeBase"/> being validated.</param>
    /// <exception cref="NotSupportedException">When an unsupported attribute is encountered on a property of the type.</exception>
    private static void ValidateNoUnsupportedPropertyAnnotations(IReadOnlyTypeBase entityType)
    {
        // Properties use conventions and annotations instead of direct attribute checking to ensure flow through EF
        // mappings and configuration.
        foreach (var property in entityType.GetProperties().Where(p => !p.IsShadowProperty()))
        {
            if (property.FindAnnotation(MongoAnnotationNames.NotSupportedAttributes) is { Value: Attribute unsupported })
            {
                var attributeTypeName = unsupported.GetType().ShortDisplayName();
                throw new NotSupportedException(
                    $"Property '{entityType.DisplayName()}.{property.Name}' is annotated with unsupported attribute '{
                        attributeTypeName}'.");
            }
        }
    }

    /// <summary>
    /// Validate that required primary keys exist and that they are aligned with the
    /// requirement of MongoDB that they be named "_id".
    /// </summary>
    /// <param name="model">The <see cref="IModel"/> to validate primary key correctness.</param>
    /// <exception cref="NotSupportedException">Thrown when composite keys are encountered which are not supported yet.</exception>
    /// <exception cref="InvalidOperationException">Thrown when an entity requiring a key does not have one, or it is not mapped to "_id".</exception>
    private static void ValidatePrimaryKeys(IModel model)
    {
        foreach (var entityType in model.GetEntityTypes().Where(e => e.IsDocumentRoot()))
        {
            ValidateEntityPrimaryKey(entityType);
        }
    }

    /// <summary>
    /// Validate that MongoDB Queryable Encryption is correctly configured for a model if being used.
    /// </summary>
    /// <param name="model">The <see cref="IModel"/> to validate Queryable Encryption correctness.</param>
    /// <param name="logger">A logger to receive validation diagnostic information.</param>
    /// <exception cref="InvalidOperationException">Thrown when the model uses Queryable Encryption but the encryption configuration is not valid.</exception>
    private static void ValidateQueryableEncryption(
        IModel model,
        IDiagnosticsLogger<DbLoggerCategory.Model.Validation> logger)
    {
        foreach (var collection in model.GetEntityTypes().Where(e => e.IsDocumentRoot()).GroupBy(e => e.GetCollectionName()))
        {
            // Data keys must be unique to an element within a collection, which entity types can share (e.g. inheritance).
            var usedDataKeys = new Dictionary<Guid, string>();
            foreach (var entityType in collection)
            {
                ValidateEntityQueryableEncryption(entityType, "", false, false, usedDataKeys, logger);
            }

            if (collection.Skip(1).Any())
            {
                ValidateSharedCollectionQueryableEncryption(collection.Key, collection);
            }
        }
    }

    /// <summary>
    /// Validate that entity types sharing a collection agree on how its encrypted elements are stored, as
    /// MongoDB Queryable Encryption is configured for a collection and not for each entity type.
    /// </summary>
    /// <param name="collectionName">The name of the collection the entity types share.</param>
    /// <param name="entityTypes">The <see cref="IEntityType"/>s stored at the root of the collection's documents.</param>
    /// <exception cref="InvalidOperationException">Thrown when the entity types have conflicting configurations for an encrypted element.</exception>
    private static void ValidateSharedCollectionQueryableEncryption(
        string collectionName,
        IEnumerable<IEntityType> entityTypes)
    {
        // Generating the schema throws if an element is encrypted differently by two of the entity types.
        var encryptedTypes = QueryableEncryptionSchemaGenerator.GenerateSchema(collectionName, entityTypes)["fields"].AsBsonArray
            .ToDictionary(f => f["path"].AsString, f => f["bsonType"].AsString);

        if (encryptedTypes.Count == 0) return;

        foreach (var entityType in entityTypes)
        {
            ValidateUnencryptedElements(entityType, "");
        }

        // An element encrypted by one entity type is encrypted for all of them, including those that map it to a property
        // or owned type without encryption configured. That works when the stored types match, otherwise writes would be rejected.
        void ValidateUnencryptedElements(IEntityType entityType, string pathPrefix)
        {
            foreach (var property in entityType.GetProperties())
            {
                if (property.GetQueryableEncryptionType() == null)
                {
                    ValidateStoredType(
                        PropertyOnEntity(property),
                        pathPrefix + property.GetElementName(),
                        BsonTypeHelper.BsonTypeToString(BsonTypeHelper.GetBsonType(property)));
                }
            }

            foreach (var navigation in entityType.GetNavigations().Where(n => n.IsEmbedded()))
            {
                var path = pathPrefix + navigation.TargetEntityType.GetContainingElementName();
                if (navigation.ForeignKey.GetQueryableEncryptionType() == null)
                {
                    ValidateStoredType(NavigationOnEntity(navigation), path, navigation.IsCollection ? "array" : "object");
                }

                ValidateUnencryptedElements(navigation.TargetEntityType, path + ".");
            }
        }

        void ValidateStoredType(string source, string path, string storedType)
        {
            if (encryptedTypes.TryGetValue(path, out var encryptedType) && storedType != encryptedType)
            {
                throw new InvalidOperationException(
                    source +
                    $" is stored as '{storedType}' but another entity type in collection '{collectionName}' encrypts the same element as '{encryptedType}'." +
                    " Entity types sharing a collection must store an encrypted element as the same type.");
            }

            // Elements can not be encrypted inside an array.
            if (storedType == "array"
                && encryptedTypes.Keys.FirstOrDefault(p => p.StartsWith(path + ".", StringComparison.Ordinal)) is { } nestedPath)
            {
                throw new InvalidOperationException(
                    source +
                    $" is stored as 'array' but another entity type in collection '{collectionName}' encrypts the element '{nestedPath}' inside it." +
                    " Entity types sharing a collection can not store an array where an encrypted element is nested.");
            }
        }
    }

    /// <summary>
    /// Validate that MongoDB Queryable Encryption is correctly configured for an entity if being used.
    /// </summary>
    /// <param name="entityType">The <see cref="IEntityType"/> being validated.</param>
    /// <param name="pathPrefix">The path of the element containing this entity including a trailing '.', or empty for a document root.</param>
    /// <param name="insideCollectionNavigation">Whether this entity is contained within a collection navigation somewhere in its hierarchy.</param>
    /// <param name="insideEncryptedOwnedEntity">Whether this entity is contained within an owned entity somewhere in its hierarchy.</param>
    /// <param name="usedDataKeys">The encryption data key ids already used, and the path of the element using each, to proactively validate re-use.</param>
    /// <param name="logger">A logger to receive validation diagnostic information.</param>
    /// <exception cref="InvalidOperationException">Thrown when the entity uses Queryable Encryption but the encryption configuration is not valid.</exception>
    private static void ValidateEntityQueryableEncryption(
        IEntityType entityType,
        string pathPrefix,
        bool insideCollectionNavigation,
        bool insideEncryptedOwnedEntity,
        Dictionary<Guid, string> usedDataKeys,
        IDiagnosticsLogger<DbLoggerCategory.Model.Validation> logger)
    {
        foreach (var property in entityType.GetProperties())
        {
            var queryableEncryptionType = property.GetQueryableEncryptionType();
            if (queryableEncryptionType == null) continue;

            if (insideCollectionNavigation)
            {
                throw new InvalidOperationException(
                    PropertyOnEntity(property) +
                    " is to be stored inside an array as it is an owned entity in a collection navigation." +
                    " Queryable Encryption does not support encryption of elements within a BSON array.");
            }

            if (insideEncryptedOwnedEntity && queryableEncryptionType != QueryableEncryptionType.NotQueryable)
            {
                throw new InvalidOperationException(
                    PropertyOnEntity(property) +
                    " is to be stored inside an encrypted object as it is a property on an owned entity." +
                    " Queryable Encryption does not support alternative encryption of elements within an encrypted object.");
            }

            var dataKeyId = property.GetEncryptionDataKeyId();
            if (dataKeyId != null && !TryUseDataKey(dataKeyId.Value, pathPrefix + property.GetElementName()))
            {
                throw new InvalidOperationException(
                    PropertyOnEntity(property) +
                    " specifies a data key id that has already been used on a different property or navigation.");
            }

            ValidatePropertyQueryableEncryptionType(property, queryableEncryptionType.Value, logger);
        }

        foreach (var navigation in entityType.GetNavigations())
        {
            if (navigation.IsEmbedded())
            {
                var navigationPath = pathPrefix + navigation.TargetEntityType.GetContainingElementName();
                var isEncryptedOwnedEntity =
                    navigation.ForeignKey.GetQueryableEncryptionType() == QueryableEncryptionType.NotQueryable;

                if (isEncryptedOwnedEntity)
                {
                    var dataKeyId = navigation.ForeignKey.GetEncryptionDataKeyId();
                    if (dataKeyId == null)
                    {
                        throw new InvalidOperationException(
                            NavigationOnEntity(navigation) + " is to be encrypted but no data key id has been specified.");
                    }

                    if (!TryUseDataKey(dataKeyId.Value, navigationPath))
                    {
                        throw new InvalidOperationException(
                            NavigationOnEntity(navigation) +
                            " specifies a data key id that has already been used on a different property or navigation.");
                    }
                }

                ValidateEntityQueryableEncryption(navigation.TargetEntityType,
                    navigationPath + ".",
                    insideCollectionNavigation || navigation.IsCollection,
                    insideEncryptedOwnedEntity || isEncryptedOwnedEntity,
                    usedDataKeys,
                    logger);
            }
        }

        // The same element can be seen more than once as derived types include the properties they inherit.
        bool TryUseDataKey(Guid dataKeyId, string path)
            => usedDataKeys.TryAdd(dataKeyId, path) || usedDataKeys[dataKeyId] == path;
    }

    /// <summary>
    /// Validate that MongoDB Queryable Encryption type is correctly configured for a property if being used.
    /// </summary>
    /// <param name="property">The <see cref="IProperty"/> being validated.</param>
    /// <param name="queryableEncryptionType">The <see cref="QueryableEncryptionType"/> configuration of the property.</param>
    /// <param name="logger">A logger to receive validation diagnostic information.</param>
    /// <exception cref="InvalidOperationException">Thrown when the property uses Queryable Encryption but the encryption configuration is not valid.</exception>
    private static void ValidatePropertyQueryableEncryptionType(
        IProperty property,
        QueryableEncryptionType queryableEncryptionType,
        IDiagnosticsLogger<DbLoggerCategory.Model.Validation> logger)
    {
        var storageType = BsonTypeHelper.GetBsonType(property);
        if (storageType == BsonType.Array)
        {
            throw new InvalidOperationException(
                PropertyOnEntity(property)
                + " is to be stored as an array."
                + " Queryable Encryption does not support encryption of elements within a BSON array.");
        }

        if (property.IsNullable)
        {
            logger.EncryptedNullablePropertyEncountered(property);
        }

        switch (queryableEncryptionType)
        {
            case QueryableEncryptionType.NotQueryable:
                break;

            case QueryableEncryptionType.Equality:
                ValidatePropertyForEqualityQueryableEncryption(property);
                break;

            case QueryableEncryptionType.Range:
                ValidatePropertyForRangeQueryableEncryption(property, logger);
                break;

            default:
                throw new InvalidOperationException(
                    PropertyOnEntity(property) + $" has unsupported query type '{queryableEncryptionType}'.");
        }
    }

    /// <summary>
    /// Validate that MongoDB Queryable Encryption is correctly configured for a property being used for equality queries.
    /// </summary>
    /// <param name="property">The <see cref="IProperty"/> being validated.</param>
    /// <exception cref="InvalidOperationException">Thrown when the equality-query property uses Queryable Encryption but the configuration is not valid.</exception>
    private static void ValidatePropertyForEqualityQueryableEncryption(IProperty property)
    {
        var bsonType = BsonTypeHelper.GetBsonType(property);
        switch (bsonType)
        {
            case BsonType.Decimal128:
            case BsonType.Double:
            case BsonType.Document:
                {
                    throw CannotBeEncryptedForEqualityException($"BsonType.{bsonType} is not a supported type.");
                }

            default:
                return;
        }

        Exception CannotBeEncryptedForEqualityException(string reason)
            => new InvalidOperationException(PropertyOnEntity(property)
                                             + $" cannot be encrypted for equality as {reason}.");
    }

    /// <summary>
    /// Validate that MongoDB Queryable Encryption is correctly configured for a property being used for range queries.
    /// </summary>
    /// <param name="property">The <see cref="IProperty"/> being validated.</param>
    /// <param name="logger">A logger to receive validation diagnostic information.</param>
    /// <exception cref="InvalidOperationException">Thrown when the range-query property uses Queryable Encryption but the configuration is not valid.</exception>
    private static void ValidatePropertyForRangeQueryableEncryption(
        IProperty property,
        IDiagnosticsLogger<DbLoggerCategory.Model.Validation> logger)
    {
        var bsonType = BsonTypeHelper.GetBsonType(property);
        switch (bsonType)
        {
            case BsonType.Decimal128:
            case BsonType.Double:
                {
                    // Just test required values are present, leave validation to QE schema checker
                    _ = property.FindAnnotation(MongoAnnotationNames.QueryableEncryptionRangeMin)?.Value ??
                        throw CannotBeEncryptedForRangeException("no min value has been specified.");

                    _ = property.FindAnnotation(MongoAnnotationNames.QueryableEncryptionRangeMax)?.Value ??
                        throw CannotBeEncryptedForRangeException("no max value has been specified.");

                    break;
                }

            case BsonType.Int32:
            case BsonType.Int64:
            case BsonType.DateTime:
                {
                    var min = property.FindAnnotation(MongoAnnotationNames.QueryableEncryptionRangeMin);
                    var max = property.FindAnnotation(MongoAnnotationNames.QueryableEncryptionRangeMax);

                    if (min?.Value == null || max?.Value == null)
                    {
                        logger.RecommendedMinMaxRangeMissing(property);
                    }

                    break;
                }

            default:
                throw CannotBeEncryptedForRangeException(
                    "only Int32, Int64, DateTime, Decimal128 and Double BsonTypes are supported.");
        }

        Exception CannotBeEncryptedForRangeException(string reason)
            => new InvalidOperationException(PropertyOnEntity(property)
                                             + $" (BsonType.{bsonType}) cannot be used for Queryable Encryption range queries as {reason}.");
    }

    /// <summary>
    /// Validate that element names meet the requirements of MongoDB and that there
    /// are no element names duplicated for an entity.
    /// </summary>
    /// <param name="model">The <see cref="IModel"/> to validate primary key correctness.</param>
    /// <exception cref="NotSupportedException">Thrown when composite keys are encountered which are not supported.</exception>
    /// <exception cref="InvalidOperationException">Thrown when an entity requiring a key does not have one, or it is not mapped to "_id".</exception>
    private static void ValidateElementNames(IModel model)
    {
        foreach (var entityType in model.GetEntityTypes())
        {
            ValidateEntityElementNames(entityType);
        }
    }

    /// <summary>
    /// Validate that an entity has a valid primary key.
    /// </summary>
    /// <param name="entityType">The <see cref="IEntityType"/> to validate the primary key of.</param>
    /// <exception cref="InvalidOperationException">Thrown when a required primary key is not found, or it is invalid.</exception>
    private static void ValidateEntityPrimaryKey(IEntityType entityType)
    {
        var primaryKey = entityType.FindPrimaryKey();
        if (primaryKey == null)
        {
            // This is either a keyless type, or will be validated to have a key in ValidateNonNullPrimaryKeys
            return;
        }

        if (primaryKey.Properties.Count == 1)
        {
            // The primary key must map to "_id"
            var primaryKeyProperty = primaryKey.Properties[0];
            var primaryKeyElementName = primaryKeyProperty.GetElementName();
            if (primaryKeyElementName != "_id")
            {
                throw new InvalidOperationException(
                    $"The entity type '{entityType.DisplayName()}' primary key property '{primaryKeyProperty.Name
                    }' must be mapped to element '_id'.");
            }
        }
    }

    /// <summary>
    /// Validate the mapped BSON element names of a given <see cref="IEntityType"/>.
    /// </summary>
    /// <param name="entityType">The <see cref="IEntityType"/> to validate the element names of.</param>
    /// <exception cref="InvalidOperationException">Thrown when naming rules are violated or duplicate names exist.</exception>
    private static void ValidateEntityElementNames(IEntityType entityType)
    {
        var elementPropertyMap = new Dictionary<string, IPropertyBase>();

        foreach (var property in entityType.GetProperties())
        {
            var elementName = property.GetElementName();
            if (string.IsNullOrWhiteSpace(elementName)) continue;

            if (elementName.StartsWith("$"))
            {
                throw new InvalidOperationException(PropertyOnEntity(property) + $" may not map to element '{elementName
                }' as it starts with the reserved character '$'.");
            }

            if (elementName.Contains('.'))
            {
                throw new InvalidOperationException(PropertyOnEntity(property) + $" may not map to element '{elementName
                }' as it contains the reserved character '.'.");
            }

            if (elementPropertyMap.TryGetValue(elementName, out var otherProperty))
            {
                throw new InvalidOperationException(
                    $"Properties '{property.Name}' and '{otherProperty.Name}' on entity type '{entityType.DisplayName()
                    }' are mapped to element '{elementName}'. Map one of them to a different BSON element.");
            }

            elementPropertyMap[elementName] = property;
        }


        var elementNavigationMap = new Dictionary<string, INavigation>();

        foreach (var navigation in entityType.GetNavigations().Where(n => n.IsEmbedded()))
        {
            var elementName = navigation.TargetEntityType.GetContainingElementName();
            if (elementName != null)
            {
                if (elementName.StartsWith('$'))
                {
                    throw new InvalidOperationException(NavigationOnEntity(navigation) + $" may not map to element '{
                        elementName}' as it starts with the reserved character '$'.");
                }

                if (elementName.Contains('.'))
                {
                    throw new InvalidOperationException(NavigationOnEntity(navigation) + $" may not map to element '{
                        elementName}' as it contains the reserved character '.'.");
                }

                if (elementPropertyMap.TryGetValue(elementName, out var otherProperty))
                {
                    throw new InvalidOperationException(
                        $"Navigation '{navigation.Name}' and Property '{otherProperty.Name}' on entity type '{
                            entityType.DisplayName()}' are mapped to element '{elementName
                            }'. Map one of them to a different BSON element.");
                }

                if (elementNavigationMap.TryGetValue(elementName, out var otherNavigation))
                {
                    throw new InvalidOperationException(
                        $"Navigations '{navigation.Name}' and '{otherNavigation.Name}' on entity type '{entityType.DisplayName()
                        }' are mapped to element '{elementName}'. Map one of them to a different BSON element.");
                }

                elementNavigationMap[elementName] = navigation;
            }
        }
    }

#if EF11
    /// <summary>
    /// Validates that the only keys that can actually be changed are shadow keys used by owned entities.
    /// </summary>
    /// <param name="key">The key to validate.</param>
    /// <param name="logger">The logger to use.</param>
    /// <exception cref="InvalidOperationException">Thrown if the key is mutable and isn't part of the shadow indexer on owned entities.</exception>
    protected override void ValidateMutableKey(
        IKey key,
        IDiagnosticsLogger<DbLoggerCategory.Model.Validation> logger)
    {
        var mutableProperty = key.Properties.FirstOrDefault(p => p.ValueGenerated.HasFlag(ValueGenerated.OnUpdate));
        if (mutableProperty != null && !mutableProperty.IsOwnedTypeOrdinalKey())
        {
            throw new InvalidOperationException(CoreStrings.MutableKeyProperty(mutableProperty.Name));
        }
    }
#else
    /// <summary>
    /// Validates that the only keys that can actually be changed are shadow keys used by owned entities.
    /// </summary>
    /// <param name="model">The model to validate.</param>
    /// <param name="logger">The logger to use.</param>
    /// <exception cref="InvalidOperationException">Thrown if mutable keys exist that aren't part of the shadow indexer on owned entities.</exception>
    protected override void ValidateNoMutableKeys(
        IModel model,
        IDiagnosticsLogger<DbLoggerCategory.Model.Validation> logger)
    {
        foreach (var entityType in model.GetEntityTypes())
        {
            foreach (var key in entityType.GetDeclaredKeys())
            {
                var mutableProperty = key.Properties.FirstOrDefault(p => p.ValueGenerated.HasFlag(ValueGenerated.OnUpdate));
                if (mutableProperty != null && !mutableProperty.IsOwnedTypeOrdinalKey())
                {
                    throw new InvalidOperationException(CoreStrings.MutableKeyProperty(mutableProperty.Name));
                }
            }
        }
    }
#endif

    /// <summary>
    /// Validate that no entities are mapped with anything except table-per-hierarchy (TPH).
    /// </summary>
    /// <param name="model">The model to validate.</param>
    /// <exception cref="NotSupportedException">Thrown if entities have any mappings except table-per-hierarchy, e.g. table-per-type.</exception>
    private static void ValidateNoTablePerType(IModel model)
    {
        foreach (var entityType in model.GetEntityTypes())
        {
            var mappingStrategy = (string?)entityType.FindAnnotation("Relational:MappingStrategy")?.Value;
            if (mappingStrategy != null && mappingStrategy != "TPH")
            {
                throw new NotSupportedException(
                    $"Entity '{entityType.DisplayName()}' is mapped with a {mappingStrategy
                    } strategy. Only TPH (the default) is supported by the MongoDB provider.");
            }
        }
    }

    /// <summary>
    /// Validate that owned entity types sharing the same CLR type have consistent property-to-element-name mappings.
    /// If two navigations use the same CLR type but map properties to different BSON element names, queries that
    /// compare owned entities cannot reliably determine which mapping to use.
    /// </summary>
    /// <param name="model">The <see cref="IModel"/> to validate.</param>
    /// <exception cref="InvalidOperationException">Thrown when the same CLR type is used as an owned entity type
    /// in multiple navigations with differing element-name mappings.</exception>
    private static void ValidateOwnedTypeMappingConsistency(IModel model)
    {
        var ownedByClrType = model.GetEntityTypes()
            .Where(e => e.IsOwned())
            .GroupBy(e => e.ClrType)
            .Where(g => g.Count() > 1);

        foreach (var group in ownedByClrType)
        {
            var entityTypes = group.ToList();
            var reference = entityTypes[0];
            var referenceMap = reference.GetProperties()
                .ToDictionary(p => p.Name, p => p.GetElementName());

            foreach (var other in entityTypes.Skip(1))
            {
                foreach (var property in other.GetProperties())
                {
                    if (!referenceMap.TryGetValue(property.Name, out var referenceElementName))
                        continue;

                    if (property.GetElementName() != referenceElementName)
                    {
                        throw new InvalidOperationException(
                            $"Owned entity type '{group.Key.ShortDisplayName()}' is used in multiple navigations " +
                            $"('{reference.DisplayName()}' and '{other.DisplayName()}') with different BSON element " +
                            $"name mappings for property '{property.Name}' ('{referenceElementName}' vs '{property.GetElementName()}'). " +
                            $"Owned entity types used in multiple navigations must have identical element-name mappings, " +
                            $"or use different CLR types.");
                    }
                }
            }
        }
    }

    private static string PropertyOnEntity(IProperty property)
        => $"Property '{property.Name}' on entity type '{property.DeclaringType.DisplayName()}'";

    private static string NavigationOnEntity(INavigation navigation)
        => $"Navigation '{navigation.Name}' on entity type '{navigation.DeclaringType.DisplayName()}'";
}
