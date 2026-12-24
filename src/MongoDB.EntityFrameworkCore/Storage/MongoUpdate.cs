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
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking.Internal;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Update;
using MongoDB.Bson;
using MongoDB.Bson.IO;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.Serializers;

namespace MongoDB.EntityFrameworkCore.Storage;

internal class MongoUpdate(IUpdateEntry entry, WriteModel<BsonDocument> model, IUpdateEntry? replaced = null)
{
    /// <summary>
    /// The <see cref="WriteModel{BsonDocument}"/> that contains both the document
    /// being modified and indication of the type of update being performed.
    /// </summary>
    public WriteModel<BsonDocument> Model
    {
        get => model;
    }

    /// <summary>
    /// The <see cref="IUpdateEntry"/> that is the source of this update.
    /// </summary>
    public IUpdateEntry Entry
    {
        get => entry;
    }

    /// <summary>
    /// For a replacement of a document (an entity removed and another added with the same primary key in one save), the
    /// <see cref="EntityState.Deleted"/> entry of the entity removed; <see cref="Entry"/> is the one added. Otherwise
    /// <see langword="null"/>.
    /// </summary>
    public IUpdateEntry? Replaced
    {
        get => replaced;
    }

    /// <summary>
    /// <see langword="true"/> if this changes an existing document (an <c>UpdateOne</c> or a <c>ReplaceOne</c>), which is
    /// matched on its filter, as opposed to inserting or deleting one.
    /// </summary>
    public bool IsUpdate
    {
        get => model.ModelType is WriteModelType.UpdateOne or WriteModelType.ReplaceOne;
    }

    /// <summary>
    /// Create an enumeration of <see cref="MongoUpdate"/> from an enumeration of EF Core-supplied
    /// <see cref="IUpdateEntry"/>.
    /// </summary>
    /// <param name="entries">The EF Core-supplied <see cref="IUpdateEntry"/> to process.</param>
    /// <param name="changedOwnerships">
    /// For each modified root that only needs its changed owned data written, the ownerships with changes beneath them. All
    /// owned data is written for a root that is not a key here.
    /// </param>
    /// <returns>An enumeration of <see cref="MongoUpdate"/> that corresponds to these updates.</returns>
    public static IEnumerable<MongoUpdate> CreateAll(
        IEnumerable<IUpdateEntry> entries,
        IReadOnlyDictionary<IUpdateEntry, HashSet<IForeignKey>>? changedOwnerships = null)
        => entries.Select(e => Create(e, changedOwnerships?.GetValueOrDefault(e))).OfType<MongoUpdate>();

    /// <summary>
    /// <see langword="true"/> if the modified <paramref name="entry"/> was marked modified as a whole, for example by
    /// <see cref="DbContext.Update"/>, rather than having some of its properties changed. Its owned data is then all written,
    /// as a disconnected entity has no entries to show which owned data was removed.
    /// </summary>
    public static bool IsMarkedModified(IUpdateEntry entry)
    {
        var properties = entry.EntityType.GetProperties()
            .Where(p => !p.IsPrimaryKey()
                        && p.GetAfterSaveBehavior() == PropertySaveBehavior.Save
                        && (p.ValueGenerated & ValueGenerated.OnUpdate) == 0)
            .ToArray();

        // Changing every property marks them all too, but then each differs from its original value.
        return properties.Length == 0
               || (properties.All(entry.IsModified)
                   && properties.Any(p => !MongoUniqueValueOrderer.CanHaveOriginalValue(entry, p)
                                          || p.GetValueComparer().Equals(entry.GetOriginalValue(p), entry.GetCurrentValue(p))));
    }

    private static MongoUpdate? Create(IUpdateEntry entry, HashSet<IForeignKey>? changedOwnerships)
        => entry.EntityState switch
        {
            EntityState.Added => ConvertAdded(entry),
            EntityState.Deleted => ConvertDeleted(entry),
            EntityState.Modified => ConvertModified(entry, changedOwnerships),
            EntityState.Detached => null,
            EntityState.Unchanged => null,
            _ => throw new NotSupportedException($"Unexpected entity state: {entry.EntityState}.")
        };

    private static MongoUpdate ConvertAdded(IUpdateEntry entry)
    {
        // An entity removed and another added with the same primary key: EF Core pairs the two entries (the added entry's
        // SharedIdentityEntry is the deleted one) and leaves the deleted one out of the entries to save, as the relational
        // providers then send one UPDATE. Inserting would collide with the document still there, and sending a delete as well
        // would leave a moment with no document, so the document is replaced in one write (EF-490).
        if (entry.SharedIdentityEntry is { EntityState: EntityState.Deleted } removed)
        {
            return ConvertReplaced(entry, removed);
        }

        var document = new BsonDocument();
        using var writer = new BsonDocumentWriter(document);

        SetStoreGeneratedValues(entry);
        WriteEntity(writer, entry);

        return new MongoUpdate(entry, new InsertOneModel<BsonDocument>(document));
    }

    private static MongoUpdate ConvertDeleted(IUpdateEntry entry)
    {
        return new MongoUpdate(entry, new DeleteOneModel<BsonDocument>(CreateWhereFilter(entry)));
    }

    private static MongoUpdate ConvertModified(IUpdateEntry entry, HashSet<IForeignKey>? changedOwnerships)
    {
        var document = new BsonDocument();
        using var writer = new BsonDocumentWriter(document);

        var whereFilter = CreateWhereFilter(entry); // Before row version incrementation
        SetStoreGeneratedValues(entry);
        WriteEntity(writer, entry, navigationFilter: changedOwnerships == null
            ? null
            : n => changedOwnerships.Contains(n.ForeignKey) || IsReordered(entry, n));

        var updateDefinition = new BsonDocumentUpdateDefinition<BsonDocument>(new BsonDocument("$set", document));
        return new MongoUpdate(entry, new UpdateOneModel<BsonDocument>(whereFilter, updateDefinition));
    }

    /// <summary>
    /// Replaces the document of <paramref name="removed"/> with the whole document of <paramref name="entry"/>, which has the
    /// same primary key. Like the relational providers' one UPDATE for the pair, it matches the document by its key and the
    /// concurrency token values <paramref name="removed"/> was loaded with (so a document changed or deleted since is a
    /// conflict, not an upsert), and everything the new entity maps is written, as for an insert.
    /// </summary>
    private static MongoUpdate ConvertReplaced(IUpdateEntry entry, IUpdateEntry removed)
    {
        var document = new BsonDocument();
        using var writer = new BsonDocumentWriter(document);

        var whereFilter = CreateWhereFilter(entry, removed); // Before row version incrementation
        ContinueRowVersions(entry, removed);
        SetStoreGeneratedValues(entry);
        WriteEntity(writer, entry);

        return new MongoUpdate(entry, new ReplaceOneModel<BsonDocument>(whereFilter, document), removed);
    }

    // The new entity has not been stored, so its row version would start again and could equal the one other contexts loaded
    // with the document it replaces, letting their stale updates through. Carry on from the version that was replaced.
    private static void ContinueRowVersions(IUpdateEntry entry, IUpdateEntry removed)
    {
        foreach (var property in entry.EntityType.GetProperties())
        {
            if (property.IsRowVersion()
                && removed.EntityType.FindProperty(property.Name) is { } removedProperty
                && removedProperty.ClrType == property.ClrType
                && removedProperty.IsRowVersion())
            {
                entry.SetStoreGeneratedValue(property, removed.GetOriginalValue(removedProperty));
            }
        }
    }

    /// <summary>
    /// Creates the filter that finds the document of <paramref name="entry"/>: its key and the original values of its
    /// concurrency tokens. For a replacement the key comes from the entity added, but the tokens from
    /// <paramref name="tokenEntry"/>, the entity removed, which is the one the stored document was loaded as.
    /// </summary>
    private static FilterDefinition<BsonDocument> CreateWhereFilter(IUpdateEntry entry, IUpdateEntry? tokenEntry = null)
    {
        _ = entry.EntityType.FindPrimaryKey() ??
            throw new InvalidOperationException($"Cannot find the primary key for the entity: {entry.EntityType.Name}");

        var document = new BsonDocument();
        using var writer = new BsonDocumentWriter(document);

        writer.WriteStartDocument();
        WriteKeyProperties(writer, entry);
        WriteConcurrencyTokens(writer, tokenEntry ?? entry);
        writer.WriteEndDocument();

        return writer.Document.Elements
            .Select(element => Builders<BsonDocument>.Filter.Eq(element.Name, element.Value))
            .Aggregate<FilterDefinition<BsonDocument>?, FilterDefinition<BsonDocument>?>(null, (current, nextFilter)
                => current == null
                    ? nextFilter
                    : Builders<BsonDocument>.Filter.And(current, nextFilter))!;
    }

    private static void WriteConcurrencyTokens(IBsonWriter writer, IUpdateEntry entry)
    {
        var concurrencyTokens = entry.EntityType.GetProperties().Where(p => p.IsConcurrencyToken).ToArray();
        foreach (var property in concurrencyTokens)
        {
            WriteProperty(writer, entry.GetOriginalValue(property), property);
        }
    }

    private static void WriteEntity(
        IBsonWriter writer,
        IUpdateEntry entry,
        Func<IProperty, bool>? propertyFilter = null,
        Func<INavigation, bool>? navigationFilter = null)
    {
        if (propertyFilter == null && entry.EntityState == EntityState.Modified)
        {
            propertyFilter = entry.IsModified;
        }

        writer.WriteStartDocument();
        WriteKeyProperties(writer, entry);
        WriteNonKeyProperties(writer, entry, propertyFilter);
        WriteOwnedEntities(writer, entry, navigationFilter);
        writer.WriteEndDocument();
    }

    private static IProperty? FindOrdinalKeyProperty(IEntityType entityType)
        => entityType.FindPrimaryKey()!.Properties.FirstOrDefault(p => p.GetElementName().Length == 0 && p.IsOwnedTypeOrdinalKey());

    private static void SetStoreGeneratedValues(IUpdateEntry entry)
    {
        foreach (var property in entry.EntityType.GetProperties())
        {
            if (entry.HasTemporaryValue(property))
            {
                entry.SetStoreGeneratedValue(property, entry.GetCurrentValue(property));
            }

            if (property.IsRowVersion())
            {
                entry.SetStoreGeneratedValue(property, entry.GetRowVersion(property));
            }
        }
    }

    private static void WriteKeyProperties(IBsonWriter writer, IUpdateEntry entry)
    {
        var keyProperties = entry.EntityType.FindPrimaryKey()?
            .Properties
            .Where(p => !p.IsOwnedTypeKey()).ToArray() ?? [];

        if (!keyProperties.Any()) return;

        var compositeKey = keyProperties.Length > 1;
        if (compositeKey)
        {
            writer.WriteName("_id");
            writer.WriteStartDocument();
        }

        foreach (var property in keyProperties)
        {
            WriteProperty(writer, entry.GetCurrentValue(property), property);
        }

        if (compositeKey)
        {
            writer.WriteEndDocument();
        }
    }

    internal static void WriteNonKeyProperties(IBsonWriter writer, IUpdateEntry entry, Func<IProperty, bool>? propertyFilter = null)
    {
        var properties = entry.EntityType.GetProperties()
            .Where(p => !p.IsPrimaryKey() && p.GetElementName() != "")
            .Where(p => propertyFilter == null || propertyFilter(p))
            .ToArray();

        foreach (var property in properties)
        {
            WriteProperty(writer, entry.GetCurrentValue(property), property);
        }
    }


    private static void WriteProperty(IBsonWriter writer, object? value, IProperty property)
    {
        var serializationInfo = BsonSerializerFactory.GetPropertySerializationInfo(property);
        writer.WriteName(serializationInfo.ElementPath?.Last() ?? serializationInfo.ElementName);
        var root = BsonSerializationContext.CreateRoot(writer);
        serializationInfo.Serializer.Serialize(root, value);
    }

    private static IEnumerable<INavigation> GetEmbeddedNavigations(IEntityType entityType)
        => entityType.GetNavigations().Where(n
            => n.ForeignKey.IsOwnership && !n.IsOnDependent && !n.ForeignKey.DeclaringEntityType.IsDocumentRoot());

    // EF does not track the order of a collection, so a reorder changes no entry. It shows as ordinal keys that no longer
    // match the positions of the items.
    private static bool IsReordered(IUpdateEntry entry, INavigation navigation)
    {
        var value = entry.GetCurrentValue(navigation);
        if (value == null) return false;

        var stateManager = ((InternalEntityEntry)entry).StateManager;
        var targetType = navigation.ForeignKey.DeclaringEntityType;
        var ordinalKeyProperty = navigation.IsCollection ? FindOrdinalKeyProperty(targetType) : null;
        var ordinal = 1;
        foreach (var dependent in navigation.IsCollection ? (IEnumerable)value : new[] { value })
        {
            var embeddedEntry = stateManager.TryGetEntry(dependent, targetType);
            // An untracked item cannot be saved. Writing the navigation fails before anything reaches the database, rather
            // than in AssignOrdinals after the write.
            if (embeddedEntry == null) return true;

            if (ordinalKeyProperty != null && (int)embeddedEntry.GetCurrentValue(ordinalKeyProperty)! != ordinal++)
            {
                return true;
            }

            if (GetEmbeddedNavigations(embeddedEntry.EntityType).Any(n => IsReordered(embeddedEntry, n)))
            {
                return true;
            }
        }

        return false;
    }

    private static void WriteOwnedEntities(IBsonWriter writer, IUpdateEntry entry, Func<INavigation, bool>? navigationFilter)
    {
        foreach (var navigation in GetEmbeddedNavigations(entry.EntityType))
        {
            if (navigationFilter != null && !navigationFilter(navigation))
            {
                continue;
            }

            var fk = navigation.ForeignKey;
            writer.WriteName(navigation.TargetEntityType.GetContainingElementName());
            var embeddedValue = entry.GetCurrentValue(navigation);

            if (embeddedValue == null)
            {
                writer.WriteNull();
            }
            else
            {
                if (navigation.IsCollection)
                {
                    writer.WriteStartArray();
                    foreach (var dependent in (IEnumerable)embeddedValue)
                    {
                        var embeddedEntry =
                            ((InternalEntityEntry)entry).StateManager.TryGetEntry(dependent,
                                navigation.ForeignKey.DeclaringEntityType)!;
                        WriteEntity(writer, embeddedEntry, _ => true);
                    }

                    writer.WriteEndArray();
                }
                else
                {
                    var embeddedEntry =
                        ((InternalEntityEntry)entry).StateManager.TryGetEntry(embeddedValue,
                            navigation.ForeignKey.DeclaringEntityType)!;
                    WriteEntity(writer, embeddedEntry, _ => true);
                }
            }
        }
    }

    /// <summary>
    /// Owned collection items have a synthetic key based on their order. Gives every item owned by
    /// <paramref name="owner"/> the key for its current position, and adds to <paramref name="entries"/> those renumbered
    /// that stayed Unchanged, so EF Core's AcceptAllChanges accepts them: EF holds the new key aside until then, and
    /// without it a later save cannot find the owner of anything added to the item.
    /// </summary>
    /// <remarks>
    /// Call only after the writes succeed. This changes tracked keys, which cascade to the foreign keys of what the items
    /// own, and EF cannot undo that for a save that fails, so the save could not be retried.
    /// </remarks>
    internal static void AssignOrdinals(InternalEntityEntry owner, IList<IUpdateEntry> entries)
    {
        foreach (var navigation in GetEmbeddedNavigations(owner.EntityType))
        {
            var value = owner.GetCurrentValue(navigation);
            if (value == null) continue;

            var fk = navigation.ForeignKey;
            if (navigation.IsCollection)
            {
                // Set temporary ordinals if existing ones are invalid
                SetTemporaryOrdinals(owner, fk, value);
            }

            var ordinal = 1;
            foreach (var dependent in navigation.IsCollection ? (IEnumerable)value : new[] { value })
            {
                var entry = owner.StateManager.TryGetEntry(dependent, fk.DeclaringEntityType)!;

                if (FindOrdinalKeyProperty(entry.EntityType) is { } ordinalKeyProperty)
                {
                    if (navigation.IsCollection && entry.HasTemporaryValue(ordinalKeyProperty))
                    {
                        entry.SetStoreGeneratedValue(ordinalKeyProperty, ordinal, setModified: false);
                    }

                    // Renumbering leaves the temporary ordinal in the property itself and holds the new one aside
                    if (entry.EntityState == EntityState.Unchanged
                        && !Equals(entry.ReadPropertyValue(ordinalKeyProperty), entry.GetCurrentValue(ordinalKeyProperty)))
                    {
                        entries.Add(entry);
                    }
                }

                AssignOrdinals(entry, entries);
                ordinal++;
            }
        }
    }

    private static void SetTemporaryOrdinals(IUpdateEntry entry, IForeignKey fk, object embeddedValue)
    {
        var embeddedOrdinal = 1;
        var ordinalKeyProperty = FindOrdinalKeyProperty(fk.DeclaringEntityType);
        if (ordinalKeyProperty == null) return;

        var stateManager = ((InternalEntityEntry)entry).StateManager;
        var shouldSetTemporaryKeys = false;
        foreach (var dependent in (IEnumerable)embeddedValue)
        {
            var embeddedEntry = stateManager.TryGetEntry(dependent, fk.DeclaringEntityType)!;

            if ((int)embeddedEntry.GetCurrentValue(ordinalKeyProperty)! != embeddedOrdinal
                && !embeddedEntry.HasTemporaryValue(ordinalKeyProperty))
            {
                // We have old persisted ordinals that are no longer valid
                // Set temporary ones to avoid key conflicts when creating new
                // non-temporary keys.
                shouldSetTemporaryKeys = true;
                break;
            }

            embeddedOrdinal++;
        }

        if (shouldSetTemporaryKeys)
        {
            var temporaryOrdinal = -1;
            foreach (var dependent in (IEnumerable)embeddedValue)
            {
                var embeddedEntry = stateManager.TryGetEntry(dependent, fk.DeclaringEntityType)!;
                embeddedEntry.SetTemporaryValue(ordinalKeyProperty, temporaryOrdinal, setModified: false);
                temporaryOrdinal--;
            }
        }
    }
}
