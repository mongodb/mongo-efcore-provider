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

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Update;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Serializers;
using MongoDB.Driver;
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.Storage;

namespace MongoDB.EntityFrameworkCore.UnitTests.Storage;

/// <summary>
/// An entity removed and another added with the same primary key in one <c>SaveChanges</c> is saved as one
/// <c>ReplaceOne</c> (EF-490). These tests build the pair in a change tracker and look at the write and its filter that
/// <see cref="MongoUpdate"/> makes of it.
/// </summary>
public class MongoUpdateReplaceTests : IDisposable
{
    private class Item
    {
        public Guid Id { get; set; }
        public string? Code { get; set; }
        public int Version { get; set; }
        public string? Note { get; set; }
    }

    private class ItemContext(DbContextOptions options) : DbContext(options)
    {
        public DbSet<Item> Items { get; set; } = null!;

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Item>().Property(i => i.Version).IsConcurrencyToken();
        }
    }

    private readonly ItemContext _db = new(
        new DbContextOptionsBuilder<ItemContext>()
            .UseMongoDB("mongodb://localhost:27017", "UnitTests")
            .ConfigureWarnings(w => w.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning))
            .Options);

    public void Dispose() => _db.Dispose();

    private IUpdateEntry EntryFor(object entity)
        => (IUpdateEntry)_db.Entry(entity).GetInfrastructure();

    private static BsonDocument Render(FilterDefinition<BsonDocument> filter)
        => filter.Render(new RenderArgs<BsonDocument>(BsonDocumentSerializer.Instance, BsonSerializer.SerializerRegistry));

    /// <summary>Loads (attaches) <paramref name="stored"/>, removes it and adds <paramref name="replacement"/>.</summary>
    private MongoUpdate Replace(Item stored, Item replacement)
    {
        replacement.Id = stored.Id;
        _db.Attach(stored);
        _db.Remove(stored);
        _db.Add(replacement);
        return Assert.Single(MongoUpdate.CreateAll([EntryFor(replacement)]));
    }

    [Fact]
    public void An_added_entry_paired_with_a_deleted_one_is_a_replace_of_the_deleted_ones_document()
    {
        var stored = new Item { Id = Guid.NewGuid(), Code = "old", Note = "old note" };
        var replacement = new Item { Code = "new" };

        var update = Replace(stored, replacement);

        Assert.Equal(WriteModelType.ReplaceOne, update.Model.ModelType);
        Assert.True(update.IsUpdate);
        Assert.Same(replacement, update.Entry.ToEntityEntry().Entity);
        Assert.Same(stored, update.Replaced!.ToEntityEntry().Entity);

        var model = (ReplaceOneModel<BsonDocument>)update.Model;
        Assert.False(model.IsUpsert);
        Assert.Equal("new", model.Replacement["Code"].AsString);
        Assert.True(model.Replacement["Note"].IsBsonNull);
    }

    [Fact]
    public void The_filter_of_a_replace_is_the_key_and_the_removed_entitys_original_concurrency_token_values()
    {
        var stored = new Item { Id = Guid.NewGuid(), Code = "old", Version = 5 };
        var replacement = new Item { Code = "new", Version = 9 };

        var update = Replace(stored, replacement);

        var filter = Render(((ReplaceOneModel<BsonDocument>)update.Model).Filter);
        Assert.Equal(2, filter.ElementCount);
        Assert.Equal(new BsonBinaryData(stored.Id, GuidRepresentation.Standard), filter["_id"]);
        Assert.Equal(5, filter["Version"].AsInt32);

        // The document written is the new entity's.
        Assert.Equal(9, ((ReplaceOneModel<BsonDocument>)update.Model).Replacement["Version"].AsInt32);
    }

    [Fact]
    public void An_added_entry_alone_is_an_insert_and_has_nothing_replaced()
    {
        var update = Assert.Single(MongoUpdate.CreateAll([EntryFor(_db.Add(new Item { Id = Guid.NewGuid() }).Entity)]));

        Assert.Equal(WriteModelType.InsertOne, update.Model.ModelType);
        Assert.False(update.IsUpdate);
        Assert.Null(update.Replaced);
    }

    [Fact]
    public void A_modified_entry_paired_with_a_deleted_one_is_still_a_set_of_its_modified_properties()
    {
        // Remove then Update of the same key: EF pairs the entries too, but only an Added one is a replace. This is as before EF-490.
        var stored = new Item { Id = Guid.NewGuid(), Code = "old" };
        _db.Attach(stored);
        _db.Remove(stored);
        var updated = new Item { Id = stored.Id, Code = "new" };
        _db.Update(updated);

        var update = Assert.Single(MongoUpdate.CreateAll([EntryFor(updated)]));

        Assert.Equal(WriteModelType.UpdateOne, update.Model.ModelType);
        Assert.True(update.IsUpdate);
        Assert.Null(update.Replaced);
    }
}
