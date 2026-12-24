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
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Internal;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.EntityFrameworkCore.Update;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.EntityFrameworkCore.Diagnostics;
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.Metadata;

namespace MongoDB.EntityFrameworkCore.Storage;

/// <summary>
/// Creates and deletes databases on MongoDB servers.
/// </summary>
/// <remarks>
/// This class is not typically used directly from application code.
/// </remarks>
public class MongoDatabaseCreator(
    IMongoClientWrapper clientWrapper,
    IDesignTimeModel designTimeModel,
    IUpdateAdapterFactory updateAdapterFactory,
    IDatabase database,
    IDiagnosticsLogger<DbLoggerCategory.Database> logger)
    : IMongoDatabaseCreator
{
    private bool _useDatabaseNameFilter = true;

    /// <inheritdoc/>
    public bool EnsureDeleted()
    {
        MongoTransactionEnlistmentManager.EnsureNoAmbientTransaction();

        if (!DatabaseExists())
            return false;

        clientWrapper.Client.DropDatabase(clientWrapper.DatabaseName);
        return true;
    }

    /// <inheritdoc/>
    public async Task<bool> EnsureDeletedAsync(CancellationToken cancellationToken = default)
    {
        MongoTransactionEnlistmentManager.EnsureNoAmbientTransaction();

        if (!await DatabaseExistsAsync(cancellationToken).ConfigureAwait(false))
            return false;

        await clientWrapper.Client.DropDatabaseAsync(clientWrapper.DatabaseName, cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <inheritdoc/>
    public bool EnsureCreated()
        => EnsureCreated(new());

    /// <inheritdoc/>
    public Task<bool> EnsureCreatedAsync(CancellationToken cancellationToken = default)
        => EnsureCreatedAsync(new(), cancellationToken);

    /// <inheritdoc/>
    public bool EnsureCreated(MongoDatabaseCreationOptions options)
    {
        // Seeding writes through SaveChanges, so fail before creating anything rather than after the collections exist.
        MongoTransactionEnlistmentManager.EnsureNoAmbientTransaction();

        var existed = DatabaseExists();

        if (options.CreateMissingCollections)
        {
            using var collectionNamesCursor = clientWrapper.Database.ListCollectionNames();
            var collectionNames = collectionNamesCursor.ToList();

            foreach (var entityType in designTimeModel.Model.GetEntityTypes().Where(e => e.IsDocumentRoot()))
            {
                var collectionName = entityType.GetCollectionName();
                if (!collectionNames.Contains(collectionName))
                {
                    collectionNames.Add(collectionName);
                    try
                    {
                        clientWrapper.Database.CreateCollection(collectionName, options.CreateCollectionOptions);
                    }
                    catch (MongoCommandException ex) when (ex.Message.Contains("already exists"))
                    {
                    }
                }
            }
        }

        if (!existed)
        {
            SeedFromModel();
        }

        if (options.CreateMissingIndexes)
        {
            CreateMissingIndexes();
        }

        if (options.CreateMissingVectorIndexes)
        {
            CreateMissingVectorIndexes();
        }

        if (options.CreateMissingSearchIndexes)
        {
            CreateMissingSearchIndexes();
        }

        if (options.WaitForVectorIndexes)
        {
            WaitForVectorIndexes(options.IndexCreationTimeout);
        }

        if (options.WaitForSearchIndexes)
        {
            WaitForSearchIndexes(options.IndexCreationTimeout);
        }

        return !existed;
    }

    /// <inheritdoc/>
    public async Task<bool> EnsureCreatedAsync(MongoDatabaseCreationOptions options, CancellationToken cancellationToken = default)
    {
        MongoTransactionEnlistmentManager.EnsureNoAmbientTransaction();

        var existed = await DatabaseExistsAsync(cancellationToken).ConfigureAwait(false);

        if (options.CreateMissingCollections)
        {
            using var collectionNamesCursor =
                await clientWrapper.Database.ListCollectionNamesAsync(null, cancellationToken).ConfigureAwait(false);
            var collectionNames = await collectionNamesCursor.ToListAsync(cancellationToken);

            foreach (var entityType in designTimeModel.Model.GetEntityTypes().Where(e => e.IsDocumentRoot()))
            {
                var collectionName = entityType.GetCollectionName();
                if (!collectionNames.Contains(collectionName))
                {
                    collectionNames.Add(collectionName);
                    try
                    {
                        await clientWrapper.Database.CreateCollectionAsync(collectionName, options.CreateCollectionOptions, cancellationToken).ConfigureAwait(false);
                    }
                    catch (MongoCommandException ex) when (ex.Message.Contains("already exists"))
                    {
                    }
                }
            }
        }

        if (!existed)
        {
            await SeedFromModelAsync(cancellationToken).ConfigureAwait(false);
        }

        if (options.CreateMissingIndexes)
        {
            await CreateMissingIndexesAsync(cancellationToken).ConfigureAwait(false);
        }

        if (options.CreateMissingVectorIndexes)
        {
            await CreateMissingVectorIndexesAsync(cancellationToken).ConfigureAwait(false);
        }

        if (options.CreateMissingSearchIndexes)
        {
            await CreateMissingSearchIndexesAsync(cancellationToken).ConfigureAwait(false);
        }

        if (options.WaitForVectorIndexes)
        {
            await WaitForVectorIndexesAsync(options.IndexCreationTimeout, cancellationToken).ConfigureAwait(false);
        }

        if (options.WaitForSearchIndexes)
        {
            await WaitForSearchIndexesAsync(options.IndexCreationTimeout, cancellationToken).ConfigureAwait(false);
        }

        return !existed;
    }

    // Used by tests. The EF8 tests use sync infra, and hence this method is used when building against EF8.
    internal void SeedFromModel()
        => database.SaveChanges(AddModelData().GetEntriesToSave());

    // Used by tests. The EF9 tests were updated to async infra, and hence this method is used when building against EF9.
    internal async Task SeedFromModelAsync(CancellationToken cancellationToken = default)
        => await database.SaveChangesAsync(AddModelData().GetEntriesToSave(), cancellationToken).ConfigureAwait(false);

    private IUpdateAdapter AddModelData()
    {
        var updateAdapter = updateAdapterFactory.CreateStandalone();
        foreach (var entityType in designTimeModel.Model.GetEntityTypes())
        {
            foreach (var targetSeed in entityType.GetSeedData())
            {
                var runtimeEntityType = updateAdapter.Model.FindEntityType(entityType.Name)!;
#if EF11
                // The string-keyed overload is obsolete in EF11 (the IProperty-keyed one exists so several complex properties of
                // the same type can get distinct values). Seed data here is keyed by name, so keep using it. See EF-311.
#pragma warning disable CS0618
#endif
                var entry = updateAdapter.CreateEntry(targetSeed, runtimeEntityType);
#if EF11
#pragma warning restore CS0618
#endif
                entry.EntityState = EntityState.Added;
            }
        }

        return updateAdapter;
    }

    /// <inheritdoc/>
    public bool CanConnect()
    {
        try
        {
            // Do anything that causes an actual database connection with no side effects
            DatabaseExists();
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <inheritdoc/>
    public async Task<bool> CanConnectAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            // Do anything that causes an actual database connection with no side effects
            await DatabaseExistsAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <inheritdoc />
    public void CreateMissingIndexes()
    {
        MongoTransactionEnlistmentManager.EnsureNoAmbientTransaction();

        var collectionNames = new List<string>();
        var existingIndexesMap = new Dictionary<string, List<string>?>();
        var indexModelsMap = new Dictionary<string, List<CreateIndexModel<BsonDocument>>?>();

        foreach (var entityType in designTimeModel.Model.GetEntityTypes().Where(e => e.IsDocumentRoot()))
        {
            var collectionName = entityType.GetCollectionName();
            if (!collectionNames.Contains(collectionName, StringComparer.Ordinal))
            {
                collectionNames.Add(collectionName);
            }

            if (!existingIndexesMap.TryGetValue(collectionName, out var indexes))
            {
                using var cursor = clientWrapper.Database.GetCollection<BsonDocument>(collectionName).Indexes.List();
                indexes = cursor.ToList().Select(i => i["name"].AsString).ToList();
                existingIndexesMap[collectionName] = indexes;
            }

            BuildIndexes(entityType, collectionName, existingIndexesMap, indexModelsMap);
        }

        foreach (var collectionName in collectionNames)
        {
            if (indexModelsMap.TryGetValue(collectionName, out var indexModels) && indexModels!.Count > 0)
            {
                var indexManager = clientWrapper.Database.GetCollection<BsonDocument>(collectionName).Indexes;
                indexManager.CreateMany(indexModels);
            }
        }
    }

    /// <inheritdoc />
    public void CreateMissingVectorIndexes()
        => CreateMissingAtlasIndexes(forVectors: true);

    /// <inheritdoc />
    public void CreateMissingSearchIndexes()
        => CreateMissingAtlasIndexes(forVectors: false);

    private void CreateMissingAtlasIndexes(bool forVectors)
    {
        MongoTransactionEnlistmentManager.EnsureNoAmbientTransaction();

        var collectionNames = new List<string>();
        var existingIndexesMap = new Dictionary<string, List<string>?>();
        var indexModelsMap = new Dictionary<string, List<CreateSearchIndexModel>?>();

        foreach (var entityType in designTimeModel.Model.GetEntityTypes().Where(e => e.IsDocumentRoot()))
        {
            // Don't try to access Atlas-specific features unless an search or vector index is defined.
            if (!HasAtlasIndexes(entityType))
            {
                continue;
            }

            var collectionName = entityType.GetCollectionName();
            if (!collectionNames.Contains(collectionName, StringComparer.Ordinal))
            {
                collectionNames.Add(collectionName);
            }

            if (!existingIndexesMap.TryGetValue(collectionName, out var indexes))
            {
                using var cursor = clientWrapper.Database.GetCollection<BsonDocument>(collectionName).SearchIndexes.List();
                indexes = cursor.ToList().Select(i => i["name"].AsString).ToList();
                existingIndexesMap[collectionName] = indexes;
            }

            BuildAtlasIndexes(entityType, collectionName, existingIndexesMap, indexModelsMap, forVectors);
        }

        foreach (var collectionName in collectionNames)
        {
            if (indexModelsMap.TryGetValue(collectionName, out var indexModels) && indexModels!.Count > 0)
            {
                var searchIndexManager = clientWrapper.Database.GetCollection<BsonDocument>(collectionName).SearchIndexes;
                searchIndexManager.CreateMany(indexModels);
            }
        }
    }

    private static bool HasAtlasIndexes(IEntityType entityType)
    {
        if (entityType.GetSearchIndexDefinitions().Count > 0)
        {
            return true;
        }

        if (entityType.GetIndexes().Any(i => i.GetVectorIndexOptions().HasValue))
        {
            return true;
        }

        foreach (var ownedEntityType in entityType.Model.GetEntityTypes().Where(o => o.FindDeclaredOwnership()?.PrincipalEntityType == entityType))
        {
            if (HasAtlasIndexes(ownedEntityType))
            {
                return true;
            }
        }

        return false;
    }

    /// <inheritdoc />
    public void CreateIndex(IIndex index)
    {
        MongoTransactionEnlistmentManager.EnsureNoAmbientTransaction();

        var collectionName = index.DeclaringEntityType.GetCollectionName();
        var vectorIndexOptions = index.GetVectorIndexOptions();

        _ = vectorIndexOptions.HasValue
            ? clientWrapper.Database.GetCollection<BsonDocument>(collectionName).SearchIndexes
                .CreateOne(index.CreateVectorIndexDocument(vectorIndexOptions.Value))
            : clientWrapper.Database.GetCollection<BsonDocument>(collectionName).Indexes
                .CreateOne(index.CreateIndexDocument());
    }

    /// <inheritdoc />
    public async Task CreateIndexAsync(IIndex index, CancellationToken cancellationToken = default)
    {
        MongoTransactionEnlistmentManager.EnsureNoAmbientTransaction();

        var collectionName = index.DeclaringEntityType.GetCollectionName();
        var vectorIndexOptions = index.GetVectorIndexOptions();

        _ = vectorIndexOptions.HasValue
            ? await clientWrapper.Database.GetCollection<BsonDocument>(collectionName).SearchIndexes
                .CreateOneAsync(index.CreateVectorIndexDocument(vectorIndexOptions.Value), cancellationToken)
            : await clientWrapper.Database.GetCollection<BsonDocument>(collectionName).Indexes
                .CreateOneAsync(index.CreateIndexDocument(), cancellationToken: cancellationToken);
    }

    /// <inheritdoc />
    public void WaitForVectorIndexes(TimeSpan? timeout = null)
        => WaitForAtlasIndexes(timeout, forVectors: true);

    /// <inheritdoc />
    public void WaitForSearchIndexes(TimeSpan? timeout = null)
        => WaitForAtlasIndexes(timeout, forVectors: false);

    private void WaitForAtlasIndexes(TimeSpan? timeout, bool forVectors)
    {
        // Don't try to access Atlas-specific features unless an Atlas vector index is defined.
        if (designTimeModel.Model.GetEntityTypes().All(e => !HasAtlasIndexes(e)))
        {
            return;
        }

        var failAfter = CalculateTimeoutDateTime(timeout);

        foreach (var collectionName in designTimeModel.Model.GetCollectionNames())
        {
            var delay = 1;
            bool isReady;
            do
            {
                isReady = true;
                using var cursor = clientWrapper.Database.GetCollection<BsonDocument>(collectionName).SearchIndexes.List();

                foreach (var indexModel in cursor.ToList())
                {
                    var isVector = indexModel.TryGetValue("type", out var typeValue)
                        && typeValue.IsString
                        && typeValue.AsString == "vectorSearch";
                    if (isVector != forVectors)
                    {
                        continue;
                    }

                    var status = indexModel["status"].AsString;

                    if (status == "FAILED")
                    {
                        throw new InvalidOperationException(BuildIndexFailureMessage(indexModel, isVector));
                    }

                    if (status != "READY")
                    {
                        var remainingBeforeTimeout = failAfter - DateTime.UtcNow;
                        if (remainingBeforeTimeout <= TimeSpan.Zero)
                        {
                            throw new InvalidOperationException(
                                "Index creation timed out. Please create indexes using MongoDB Compass or the mongosh shell.");
                        }

                        if (isVector)
                        {
                            logger.WaitingForVectorIndex(remainingBeforeTimeout);
                        }
                        else
                        {
                            logger.WaitingForSearchIndex(remainingBeforeTimeout);
                        }

                        isReady = false;
                        Thread.Sleep(NextPollDelay(ref delay, remainingBeforeTimeout));
                        break;
                    }
                }
            } while (!isReady);
        }
    }

    // Doubles the delay between status checks, without sleeping past the deadline so that the last check is made at it.
    private static TimeSpan NextPollDelay(ref int delay, TimeSpan remaining)
    {
        var next = TimeSpan.FromMilliseconds(delay *= 2);
        return next < remaining ? next : remaining;
    }

    private static DateTimeOffset CalculateTimeoutDateTime(TimeSpan? timeout)
    {
        timeout ??= TimeSpan.FromSeconds(60);
        return timeout.Value == TimeSpan.Zero
            ? DateTimeOffset.MaxValue
            : DateTime.UtcNow.Add(timeout.Value);
    }

    private static string BuildIndexFailureMessage(BsonDocument indexModel, bool isVector)
    {
        var indexName = indexModel.GetValue("name", (BsonValue)"<unknown>");
        if (!isVector)
        {
            return $"Failed to build the search index '{indexName}'.";
        }

        var path = TryGetVectorIndexPath(indexModel);
        return path == null
            ? $"Failed to build the vector index '{indexName}'."
            : $"Failed to build the vector index '{indexName}' for path '{path}'.";
    }

    private static string? TryGetVectorIndexPath(BsonDocument indexModel)
        => indexModel.TryGetValue("latestDefinition", out var definition)
           && definition is BsonDocument definitionDoc
           && definitionDoc.TryGetValue("fields", out var fields)
           && fields is BsonArray { Count: > 0 } fieldsArray
           && fieldsArray[0] is BsonDocument firstField
           && firstField.TryGetValue("path", out var path)
            ? path.ToString()
            : null;

    /// <inheritdoc />
    public async Task CreateMissingIndexesAsync(CancellationToken cancellationToken = default)
    {
        MongoTransactionEnlistmentManager.EnsureNoAmbientTransaction();

        var collectionNames = new List<string>();
        var existingIndexesMap = new Dictionary<string, List<string>?>();
        var indexModelsMap = new Dictionary<string, List<CreateIndexModel<BsonDocument>>?>();

        foreach (var entityType in designTimeModel.Model.GetEntityTypes().Where(e => e.IsDocumentRoot()))
        {
            var collectionName = entityType.GetCollectionName();
            if (!collectionNames.Contains(collectionName, StringComparer.Ordinal))
            {
                collectionNames.Add(collectionName);
            }

            if (!existingIndexesMap.TryGetValue(collectionName, out var indexes))
            {
                using var cursor = await clientWrapper.Database.GetCollection<BsonDocument>(collectionName).Indexes.ListAsync(cancellationToken).ConfigureAwait(false);
                indexes = (await cursor.ToListAsync(cancellationToken: cancellationToken).ConfigureAwait(false)).Select(i => i["name"].AsString).ToList();
                existingIndexesMap[collectionName] = indexes;
            }

            BuildIndexes(entityType, collectionName, existingIndexesMap, indexModelsMap);
        }

        foreach (var collectionName in collectionNames)
        {
            if (indexModelsMap.TryGetValue(collectionName, out var indexModels) && indexModels!.Count > 0)
            {
                var indexManager = clientWrapper.Database.GetCollection<BsonDocument>(collectionName).Indexes;
                await indexManager.CreateManyAsync(indexModels, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <inheritdoc />
    public Task CreateMissingVectorIndexesAsync(CancellationToken cancellationToken = default)
        => CreateMissingAtlasIndexesAsync(forVectors: true, cancellationToken);

    /// <inheritdoc />
    public Task CreateMissingSearchIndexesAsync(CancellationToken cancellationToken = default)
        => CreateMissingAtlasIndexesAsync(forVectors: false, cancellationToken);

    private async Task CreateMissingAtlasIndexesAsync(bool forVectors, CancellationToken cancellationToken)
    {
        MongoTransactionEnlistmentManager.EnsureNoAmbientTransaction();

        var collectionNames = new List<string>();
        var existingIndexesMap = new Dictionary<string, List<string>?>();
        var indexModelsMap = new Dictionary<string, List<CreateSearchIndexModel>?>();

        foreach (var entityType in designTimeModel.Model.GetEntityTypes().Where(e => e.IsDocumentRoot()))
        {
            // Don't try to access Atlas-specific features unless an Atlas vector index is defined.
            if (!HasAtlasIndexes(entityType))
            {
                continue;
            }

            var collectionName = entityType.GetCollectionName();
            if (!collectionNames.Contains(collectionName, StringComparer.Ordinal))
            {
                collectionNames.Add(collectionName);
            }

            if (!existingIndexesMap.TryGetValue(collectionName, out var indexes))
            {
                using var cursor = await clientWrapper.Database.GetCollection<BsonDocument>(collectionName).SearchIndexes.ListAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
                indexes = (await cursor.ToListAsync(cancellationToken: cancellationToken).ConfigureAwait(false)).Select(i => i["name"].AsString).ToList();
                existingIndexesMap[collectionName] = indexes;
            }

            BuildAtlasIndexes(entityType, collectionName, existingIndexesMap, indexModelsMap, forVectors);
        }

        foreach (var collectionName in collectionNames)
        {
            if (indexModelsMap.TryGetValue(collectionName, out var indexModels) && indexModels!.Count > 0)
            {
                var searchIndexManager = clientWrapper.Database.GetCollection<BsonDocument>(collectionName).SearchIndexes;
                await searchIndexManager.CreateManyAsync(indexModels, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <inheritdoc />
    public Task WaitForVectorIndexesAsync(TimeSpan? timeout = null, CancellationToken cancellationToken = default)
        => WaitForAtlasIndexesAsync(timeout, forVectors: true, cancellationToken);

    /// <inheritdoc />
    public Task WaitForSearchIndexesAsync(TimeSpan? timeout = null, CancellationToken cancellationToken = default)
        => WaitForAtlasIndexesAsync(timeout, forVectors: false, cancellationToken);

    private async Task WaitForAtlasIndexesAsync(TimeSpan? timeout, bool forVectors, CancellationToken cancellationToken)
    {
        // Don't try to access Atlas-specific features unless an Atlas vector index is defined.
        if (designTimeModel.Model.GetEntityTypes().All(e => !HasAtlasIndexes(e)))
        {
            return;
        }

        var failAfter = CalculateTimeoutDateTime(timeout);
        foreach (var collectionName in designTimeModel.Model.GetCollectionNames())
        {
            var delay = 1;
            bool isReady;
            do
            {
                isReady = true;
                using var cursor = await clientWrapper.Database.GetCollection<BsonDocument>(collectionName).SearchIndexes.ListAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
                var indexModels = await cursor.ToListAsync(cancellationToken: cancellationToken).ConfigureAwait(false);

                foreach (var indexModel in indexModels)
                {
                    var isVector = indexModel.TryGetValue("type", out var typeValue)
                        && typeValue.IsString
                        && typeValue.AsString == "vectorSearch";
                    if (isVector != forVectors)
                    {
                        continue;
                    }

                    var status = indexModel["status"].AsString;

                    if (status == "FAILED")
                    {
                        throw new InvalidOperationException(BuildIndexFailureMessage(indexModel, forVectors));
                    }

                    if (status != "READY")
                    {
                        var remainingBeforeTimeout = failAfter - DateTime.UtcNow;
                        if (remainingBeforeTimeout <= TimeSpan.Zero)
                        {
                            throw new InvalidOperationException(
                                "Index creation timed out. Please create indexes using MongoDB Compass or the mongosh shell.");
                        }

                        if (forVectors)
                        {
                            logger.WaitingForVectorIndex(remainingBeforeTimeout);
                        }
                        else
                        {
                            logger.WaitingForSearchIndex(remainingBeforeTimeout);
                        }

                        isReady = false;
                        await Task.Delay(NextPollDelay(ref delay, remainingBeforeTimeout), cancellationToken).ConfigureAwait(false);
                        break;
                    }
                }
            } while (!isReady);
        }
    }

    private void BuildIndexes(
        IEntityType entityType,
        string collectionName,
        Dictionary<string, List<string>?> existingIndexesMap,
        Dictionary<string, List<CreateIndexModel<BsonDocument>>?> indexModelsMap)
    {
        var existingIndexes = existingIndexesMap[collectionName]!;

        if (!indexModelsMap.TryGetValue(collectionName, out var indexModels))
        {
            indexModels = [];
            indexModelsMap[collectionName] = indexModels;
        }

        foreach (var index in entityType.GetIndexes().Where(i => !i.GetVectorIndexOptions().HasValue))
        {
            var name = index.Name;
            Debug.Assert(name != null, "Index name should have been set by IndexNamingConvention.");

            if (!existingIndexes.Contains(name))
            {
                existingIndexes.Add(name);
                indexModels!.Add(index.CreateIndexDocument());
            }
        }

        foreach (var key in entityType.GetKeys().Where(k => !k.IsPrimaryKey()))
        {
            var name = key.MakeIndexName();
            if (!existingIndexes.Contains(name))
            {
                existingIndexes.Add(name);
                indexModels!.Add(key.CreateKeyIndexDocument(name));
            }
        }

        var ownedEntityTypes = designTimeModel.Model.GetEntityTypes().Where(o => o.FindDeclaredOwnership()?.PrincipalEntityType == entityType);

        foreach (var ownedEntityType in ownedEntityTypes)
        {
            BuildIndexes(ownedEntityType, collectionName, existingIndexesMap, indexModelsMap);
        }
    }

    private void BuildAtlasIndexes(
        IEntityType entityType,
        string collectionName,
        Dictionary<string, List<string>?> existingIndexesMap,
        Dictionary<string, List<CreateSearchIndexModel>?> indexModelsMap,
        bool forVectorIndexes)
    {
        if (!existingIndexesMap.TryGetValue(collectionName, out var existingIndexes))
        {
            existingIndexesMap[collectionName] = existingIndexes = new List<string>();
        }

        if (!indexModelsMap.TryGetValue(collectionName, out var indexModels))
        {
            indexModels = [];
            indexModelsMap[collectionName] = indexModels;
        }

        if (forVectorIndexes)
        {
            foreach (var index in entityType.GetIndexes().Where(i => i.GetVectorIndexOptions().HasValue))
            {
                var name = index.Name;
                Debug.Assert(name != null, "Index name should have been set by IndexNamingConvention.");

                var options = index.GetVectorIndexOptions()!.Value;
                if (!existingIndexes!.Contains(name))
                {
                    indexModels!.Add(index.CreateVectorIndexDocument(options));
                    existingIndexes.Add(name);
                }
            }

            var ownedEntityTypes = designTimeModel.Model.GetEntityTypes()
                .Where(o => o.FindDeclaredOwnership()?.PrincipalEntityType == entityType);

            foreach (var ownedEntityType in ownedEntityTypes)
            {
                BuildAtlasIndexes(ownedEntityType, collectionName, existingIndexesMap, indexModelsMap, forVectorIndexes: true);
            }
        }
        else
        {
            foreach (var index in entityType.GetSearchIndexDefinitions())
            {
                var name = index.Name;
                Debug.Assert(name != null, "Index name should have been set on creation.");

                if (!existingIndexes!.Contains(name))
                {
                    indexModels!.Add(new CreateSearchIndexModel(name, SearchIndexType.Search, index.ToBson().AsBsonDocument));
                    existingIndexes.Add(name);
                }
            }

            var ownedEntityTypes = designTimeModel.Model.GetEntityTypes()
                .Where(o => o.FindDeclaredOwnership()?.PrincipalEntityType == entityType);

            foreach (var ownedEntityType in ownedEntityTypes)
            {
                BuildAtlasIndexes(ownedEntityType, collectionName, existingIndexesMap, indexModelsMap, forVectorIndexes: false);
            }
        }
    }

    /// <inheritdoc/>
    public bool DatabaseExists()
    {
        if (_useDatabaseNameFilter)
        {
            try
            {
                return clientWrapper.Client.ListDatabaseNames(BuildListDbNameFilterOptions()).Any();
            }
            catch (MongoCommandException ex) when (ex.ErrorMessage.Contains("filter"))
            {
                // Shared cluster does not support filtering database names so fallback
                _useDatabaseNameFilter = false;
            }
        }

        return clientWrapper.Client.ListDatabaseNames().ToList().Any(d => d == clientWrapper.DatabaseName);
    }

    /// <inheritdoc/>
    public async Task<bool> DatabaseExistsAsync(CancellationToken cancellationToken = default)
    {
        if (_useDatabaseNameFilter)
        {
            try
            {
                using var cursor = await clientWrapper.Client
                    .ListDatabaseNamesAsync(BuildListDbNameFilterOptions(), cancellationToken).ConfigureAwait(false);
                return await cursor.AnyAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (MongoCommandException ex) when (ex.ErrorMessage.Contains("filter"))
            {
                // Shared cluster does not support filtering database names so fallback
                _useDatabaseNameFilter = false;
            }
        }

        using var allCursor = await clientWrapper.Client.ListDatabaseNamesAsync(cancellationToken).ConfigureAwait(false);
        var listOfDatabases = await allCursor.ToListAsync(cancellationToken).ConfigureAwait(false);
        return listOfDatabases.Any(d => d == clientWrapper.DatabaseName);
    }

    private ListDatabaseNamesOptions BuildListDbNameFilterOptions()
        => new() { Filter = Builders<BsonDocument>.Filter.Eq("name", clientWrapper.DatabaseName) };

}
