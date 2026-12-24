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
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Metadata.Conventions;
using Microsoft.EntityFrameworkCore.Metadata.Conventions.Infrastructure;
using MongoDB.EntityFrameworkCore.Extensions;

namespace MongoDB.EntityFrameworkCore.Metadata.Conventions;

/// <summary>
/// Runs when the model has been built to find all indexes and give a MongoDB-specific default name to any index that does
/// not already have a name.
/// </summary>
public class IndexNamingConvention : IModelFinalizingConvention
{
    /// <summary>
    /// Creates a <see cref="IndexNamingConvention" /> with required dependencies.
    /// </summary>
    /// <param name="dependencies">The <see cref="ProviderConventionSetBuilderDependencies"/> this convention depends upon.</param>
    public IndexNamingConvention(ProviderConventionSetBuilderDependencies dependencies)
    {
    }

    /// <inheritdoc/>
    public void ProcessModelFinalizing(IConventionModelBuilder modelBuilder, IConventionContext<IConventionModelBuilder> context)
    {
        var unnamedVectorIndexes = GetVectorIndexes(modelBuilder.Metadata)
            .Where(i => i.Name == null)
            .Select(Identify)
            .ToList();

        foreach (var entityType in modelBuilder.Metadata.GetEntityTypes().Where(e => e.IsDocumentRoot()))
        {
            ProcessEntityType(entityType);
        }

        QualifyCollidingVectorIndexNames(modelBuilder.Metadata, unnamedVectorIndexes);
    }

    private static IEnumerable<IConventionIndex> GetVectorIndexes(IConventionModel model)
        => model.GetEntityTypes()
            .SelectMany(e => e.GetDeclaredIndexes())
            .Where(i => i.GetVectorIndexOptions().HasValue);

    // Identifies an index across renaming, which replaces the index object.
    private static (IConventionEntityType EntityType, string PropertyNames) Identify(IConventionIndex index)
        => (index.DeclaringEntityType, string.Join(",", index.Properties.Select(p => p.Name)));

    // Index names are unique per collection, so vector indexes on different paths can't share a default name. Only
    // those that collide are qualified, leaving the names of all other indexes as they were. This runs after
    // ReplaceIndex, so that an override of it gets to name every index first.
    private static void QualifyCollidingVectorIndexNames(
        IConventionModel model,
        List<(IConventionEntityType EntityType, string PropertyNames)> unnamedIndexes)
    {
        var collidingIndexes = GetVectorIndexes(model)
            .GroupBy(i => (Collection: i.DeclaringEntityType.GetDocumentRoot().GetCollectionName(), i.Name))
            .Where(g => g.Select(i => i.GetFullElementPath()).Distinct(StringComparer.Ordinal).Count() > 1)
            .SelectMany(g => g.Where(i => unnamedIndexes.Contains(Identify(i))))
            .ToList();

        foreach (var index in collidingIndexes)
        {
            ReplaceIndex(index, index.MakeQualifiedVectorIndexName());
        }
    }

    private void ProcessEntityType(IConventionEntityType entityType)
    {
        foreach (var index in entityType.GetIndexes().Where(p => p.Name == null).ToList())
        {
            ReplaceIndex(index);
        }

        var ownedEntityTypes = entityType.GetReferencingForeignKeys()
            .Where(k => k.IsOwnership && k.PrincipalEntityType == entityType)
            .Select(k => k.DeclaringEntityType);

        foreach (var ownedEntityType in ownedEntityTypes)
        {
            ProcessEntityType(ownedEntityType);
        }
    }

    /// <summary>
    /// Replaces the given index with a new one which is the same but with options changed. Override this method to
    /// change the default naming pattern.
    /// </summary>
    /// <param name="index">The <see cref="IIndex"/> that is being named.</param>
    protected virtual void ReplaceIndex(IConventionIndex index)
        => ReplaceIndex(index, index.MakeIndexName());

    private static void ReplaceIndex(IConventionIndex index, string name)
    {
        var entityType = index.DeclaringEntityType;
        entityType.RemoveIndex(index);

        var newIndex = entityType.AddIndex(
            index.Properties,
            name)!;

        newIndex.SetIsUnique(index.IsUnique);
        newIndex.SetIsDescending(index.IsDescending);

        var creationOptions = index.GetCreateIndexOptions();
        if (creationOptions != null)
        {
            newIndex.SetCreateIndexOptions(creationOptions);
        }

        var vectorOptions = index.GetVectorIndexOptions();
        if (vectorOptions.HasValue)
        {
            newIndex.SetVectorIndexOptions(vectorOptions);
        }
    }
}
