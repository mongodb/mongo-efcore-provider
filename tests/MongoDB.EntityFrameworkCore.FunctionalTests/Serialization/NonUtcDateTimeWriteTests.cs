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

using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.EntityFrameworkCore.Extensions;
using static MongoDB.EntityFrameworkCore.FunctionalTests.Serialization.NonUtcDateTimeTestHelpers;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Serialization;

/// <summary>
/// The write paths of <c>MongoUpdate</c> other than a plain insert or update of a root property: concurrency tokens, the
/// replacement of a removed entity by an added one with the same key, keys, owned entities and seed data.
/// </summary>
public class NonUtcDateTimeWriteTests(TemporaryDatabaseFixture database) : BaseSerializationTests(database)
{
    private class Inner
    {
        public DateTime When { get; set; }
    }

    private class Doc : BaseIdEntity
    {
        public DateTime Stamp { get; set; }
        public DateTime Token { get; set; }
        public string Name { get; set; } = "x";
        public Inner? Owned { get; set; }
    }

    private class Basket : BaseIdEntity
    {
        public List<Inner> Items { get; set; } = [];
    }

    private class KeyedByDate
    {
        public DateTime Id { get; set; }
        public string Name { get; set; } = "a";
    }

    private static void ConfigureDoc(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Doc>().Property(d => d.Token).IsConcurrencyToken();
        modelBuilder.Entity<Doc>().OwnsOne(d => d.Owned);
    }

    private IMongoCollection<Doc> SeedDoc([CallerMemberName] string? name = null)
    {
        var collection = Database.CreateCollection<Doc>(name);
        using var seed = SingleEntityDbContext.Create(collection, ConfigureDoc);
        seed.Entities.Add(new Doc {Stamp = Utc, Token = Utc, Owned = new Inner {When = Utc}});
        seed.SaveChanges();
        return collection;
    }

    private static ObjectId StoredId(IMongoCollection<Doc> collection)
        => collection.Find(FilterDefinition<Doc>.Empty).Single().id;

    [Fact]
    public void Update_with_non_utc_original_concurrency_token_throws()
    {
        var collection = SeedDoc();
        using var db = SingleEntityDbContext.Create(collection, ConfigureDoc);
        var doc = new Doc {id = StoredId(collection), Stamp = Utc, Token = Unspecified};
        db.Attach(doc);
        doc.Name = "changed";

        AssertRejected(() => db.SaveChanges(), "Doc.Token");
        Assert.Equal("x", collection.Find(FilterDefinition<Doc>.Empty).Single().Name);
    }

    [Fact]
    public void Delete_with_non_utc_original_concurrency_token_throws()
    {
        var collection = SeedDoc();
        using var db = SingleEntityDbContext.Create(collection, ConfigureDoc);
        var doc = new Doc {id = StoredId(collection), Stamp = Utc, Token = Unspecified};
        db.Attach(doc);
        db.Remove(doc);

        AssertRejected(() => db.SaveChanges(), "Doc.Token");
        Assert.Equal(1, collection.CountDocuments(FilterDefinition<Doc>.Empty));
    }

    [Fact]
    public void Replace_with_non_utc_original_concurrency_token_on_the_removed_entity_throws()
    {
        var collection = SeedDoc();
        using var db = SingleEntityDbContext.Create(collection, ConfigureDoc);
        var id = StoredId(collection);
        var removed = new Doc {id = id, Stamp = Utc, Token = Unspecified};
        db.Attach(removed);
        db.Remove(removed);
        db.Add(new Doc {id = id, Stamp = Utc, Token = Utc});

        AssertRejected(() => db.SaveChanges(), "Doc.Token");
    }

    [Fact]
    public void Replace_with_non_utc_value_in_the_replacement_throws()
    {
        var collection = SeedDoc();
        using var db = SingleEntityDbContext.Create(collection, ConfigureDoc);
        var old = db.Entities.Single();
        db.Remove(old);
        db.Add(new Doc {id = old.id, Stamp = Unspecified, Token = Utc});

        AssertRejected(() => db.SaveChanges(), "Doc.Stamp");

        using var read = SingleEntityDbContext.Create(collection, ConfigureDoc);
        Assert.Equal(Utc, read.Entities.Single().Stamp);
    }

    [Fact]
    public void Replace_with_utc_values_round_trips()
    {
        var collection = SeedDoc();
        using (var db = SingleEntityDbContext.Create(collection, ConfigureDoc))
        {
            var old = db.Entities.Single();
            db.Remove(old);
            db.Add(new Doc {id = old.id, Stamp = Utc.AddDays(1), Token = Utc});
            db.SaveChanges();
        }

        using var read = SingleEntityDbContext.Create(collection, ConfigureDoc);
        var stored = read.Entities.Single();
        Assert.Equal(Utc.AddDays(1), stored.Stamp);
        Assert.Equal(DateTimeKind.Utc, stored.Stamp.Kind);
    }

    [Fact]
    public void Insert_with_non_utc_DateTime_key_throws()
    {
        var collection = Database.CreateCollection<KeyedByDate>();
        using var db = SingleEntityDbContext.Create(collection);
        db.Entities.Add(new KeyedByDate {Id = Unspecified});

        AssertRejected(() => db.SaveChanges(), "KeyedByDate.Id");
        Assert.Equal(0, collection.CountDocuments(FilterDefinition<KeyedByDate>.Empty));
    }

    [Fact]
    public void Insert_with_utc_DateTime_key_round_trips()
    {
        var collection = Database.CreateCollection<KeyedByDate>();
        using (var db = SingleEntityDbContext.Create(collection))
        {
            db.Entities.Add(new KeyedByDate {Id = Utc});
            db.SaveChanges();
        }

        using var read = SingleEntityDbContext.Create(collection);
        Assert.Equal(Utc, read.Entities.Single().Id);
    }

    [Fact]
    public void Update_of_an_owned_entity_to_non_utc_throws()
    {
        var collection = SeedDoc();
        using var db = SingleEntityDbContext.Create(collection, ConfigureDoc);
        var doc = db.Entities.Single();
        doc.Owned!.When = Unspecified.AddHours(3);

        AssertRejected(() => db.SaveChanges(), "Inner.When");

        using var read = SingleEntityDbContext.Create(collection, ConfigureDoc);
        Assert.Equal(Utc, read.Entities.Single().Owned!.When);
    }

    private static void ConfigureBasket(ModelBuilder modelBuilder)
        => modelBuilder.Entity<Basket>().OwnsMany(b => b.Items);

    [Fact]
    public void Insert_of_an_owned_collection_element_with_non_utc_throws()
    {
        var collection = Database.CreateCollection<Basket>();
        using var db = SingleEntityDbContext.Create(collection, ConfigureBasket);
        db.Entities.Add(new Basket {Items = [new Inner {When = Utc}, new Inner {When = Unspecified}]});

        AssertRejected(() => db.SaveChanges(), "Inner.When");
        Assert.Equal(0, collection.CountDocuments(FilterDefinition<Basket>.Empty));
    }

    [Fact]
    public void Update_of_an_owned_collection_element_to_non_utc_throws()
    {
        var collection = Database.CreateCollection<Basket>();
        using (var seed = SingleEntityDbContext.Create(collection, ConfigureBasket))
        {
            seed.Entities.Add(new Basket {Items = [new Inner {When = Utc}, new Inner {When = Utc}]});
            seed.SaveChanges();
        }

        using var db = SingleEntityDbContext.Create(collection, ConfigureBasket);
        db.Entities.Single().Items[1].When = Unspecified.AddHours(3);

        AssertRejected(() => db.SaveChanges(), "Inner.When");

        using var read = SingleEntityDbContext.Create(collection, ConfigureBasket);
        Assert.All(read.Entities.Single().Items, i => Assert.Equal(Utc, i.When));
    }

    [Fact]
    public async Task UpdateAsync_to_non_utc_throws()
    {
        var collection = SeedDoc();
        using var db = SingleEntityDbContext.Create(collection, ConfigureDoc);
        var doc = await db.Entities.SingleAsync();
        doc.Stamp = Local.AddHours(5);

        await AssertRejectedAsync(() => db.SaveChangesAsync(), "Doc.Stamp");
    }

    private class SeedContext(IMongoCollection<Doc> collection, DateTime stamp) : DbContext
    {
        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            // A fresh database: EnsureCreated seeds only a database that did not exist.
            => optionsBuilder
                .UseMongoDB(
                    collection.Database.Client,
                    collection.Database.DatabaseNamespace.DatabaseName + "_seed" + Guid.NewGuid().ToString("N")[..8])
                // Each context has its own database name, so its own internal service provider.
                .ConfigureWarnings(w => w.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning));

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<Doc>().ToCollection(collection.CollectionNamespace.CollectionName)
                .HasData(new Doc {id = ObjectId.GenerateNewId(), Stamp = stamp, Token = Utc});
    }

    [Fact]
    public void EnsureCreated_seeding_non_utc_data_throws()
    {
        var collection = Database.CreateCollection<Doc>();
        using var db = new SeedContext(collection, Unspecified);

        AssertRejected(() => db.Database.EnsureCreated());
    }

    [Fact]
    public void EnsureCreated_seeding_utc_data_works()
    {
        var collection = Database.CreateCollection<Doc>();
        using var db = new SeedContext(collection, Utc);
        try
        {
            Assert.True(db.Database.EnsureCreated());
            Assert.Equal(Utc, db.Set<Doc>().Single().Stamp);
        }
        finally
        {
            db.Database.EnsureDeleted();
        }
    }
}
