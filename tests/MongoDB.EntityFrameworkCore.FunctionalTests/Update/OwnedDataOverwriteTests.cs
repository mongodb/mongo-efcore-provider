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
using MongoDB.Bson;
using MongoDB.Driver;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Update;

/// <summary>
/// An update writes only the owned references and collections that changed, unless the whole entity was marked modified.
/// </summary>
public class OwnedDataOverwriteTests(TemporaryDatabaseFixture database)
    : IClassFixture<TemporaryDatabaseFixture>
{
    [Fact]
    public void Updating_a_root_property_on_an_attached_stub_keeps_owned_data()
    {
        var collection = database.CreateCollection<Person>();
        var id = Seed(collection);

        {
            using var db = SingleEntityDbContext.Create(collection);
            var stub = new Person { Id = id };
            db.Attach(stub);
            db.Entry(stub).Property(p => p.Name).CurrentValue = "renamed";
            db.SaveChanges();
        }

        AssertStored(collection, id, "{ Age: 5, Name: 'renamed', Home: { City: 'C', Zip: 'Z' }, Items: [ { N: 'i', Q: 1 } ] }");
    }

    [Fact]
    public void Updating_a_root_property_keeps_a_concurrent_change_to_owned_data()
    {
        var collection = database.CreateCollection<Person>();
        var id = Seed(collection);

        {
            using var db1 = SingleEntityDbContext.Create(collection);
            using var db2 = SingleEntityDbContext.Create(collection);
            var person1 = db1.Entities.Single(p => p.Id == id);
            var person2 = db2.Entities.Single(p => p.Id == id);

            person2.Home!.City = "NewCity";
            db2.SaveChanges();

            person1.Name = "NewName";
            db1.SaveChanges();
        }

        AssertStored(collection, id, "{ Age: 5, Name: 'NewName', Home: { City: 'NewCity', Zip: 'Z' }, Items: [ { N: 'i', Q: 1 } ] }");
    }

    // Control: the reverse order. Root scalars are filtered to the modified ones, so this one is expected to pass.
    [Fact]
    public void Updating_owned_data_keeps_a_concurrent_change_to_a_root_property()
    {
        var collection = database.CreateCollection<Person>();
        var id = Seed(collection);

        {
            using var db1 = SingleEntityDbContext.Create(collection);
            using var db2 = SingleEntityDbContext.Create(collection);
            var person1 = db1.Entities.Single(p => p.Id == id);
            var person2 = db2.Entities.Single(p => p.Id == id);

            person2.Name = "NewName";
            db2.SaveChanges();

            person1.Home!.City = "NewCity";
            db1.SaveChanges();
        }

        AssertStored(collection, id, "{ Age: 5, Name: 'NewName', Home: { City: 'NewCity', Zip: 'Z' }, Items: [ { N: 'i', Q: 1 } ] }");
    }

    [Fact]
    public void Updating_owned_data_keeps_a_concurrent_change_to_other_owned_data()
    {
        var collection = database.CreateCollection<Person>();
        var id = Seed(collection);

        {
            using var db1 = SingleEntityDbContext.Create(collection);
            using var db2 = SingleEntityDbContext.Create(collection);
            var person1 = db1.Entities.Single(p => p.Id == id);
            var person2 = db2.Entities.Single(p => p.Id == id);

            person2.Items[0].Q = 2;
            db2.SaveChanges();

            person1.Home!.City = "NewCity";
            db1.SaveChanges();
        }

        AssertStored(collection, id, "{ Age: 5, Name: 'n', Home: { City: 'NewCity', Zip: 'Z' }, Items: [ { N: 'i', Q: 2 } ] }");
    }

    [Fact]
    public void Adding_owned_data_to_an_attached_stub_keeps_the_other_owned_data()
    {
        var collection = database.CreateCollection<Person>();
        var id = Seed(collection);

        {
            using var db = SingleEntityDbContext.Create(collection);
            var stub = new Person { Id = id };
            db.Attach(stub);
            stub.Home = new Address { City = "NewCity", Zip = "NewZip" };
            db.SaveChanges();
        }

        AssertStored(collection, id, "{ Age: 5, Name: 'n', Home: { City: 'NewCity', Zip: 'NewZip' }, Items: [ { N: 'i', Q: 1 } ] }");
    }

    [Fact]
    public void Setting_an_owned_reference_to_null_is_saved()
    {
        var collection = database.CreateCollection<Person>();
        var id = Seed(collection);

        {
            using var db = SingleEntityDbContext.Create(collection);
            db.Entities.Single(p => p.Id == id).Home = null;
            db.SaveChanges();
        }

        AssertStored(collection, id, "{ Age: 5, Name: 'n', Home: null, Items: [ { N: 'i', Q: 1 } ] }");
    }

    [Fact]
    public void Removing_the_last_owned_collection_item_is_saved()
    {
        var collection = database.CreateCollection<Person>();
        var id = Seed(collection);

        {
            using var db = SingleEntityDbContext.Create(collection);
            db.Entities.Single(p => p.Id == id).Items.Clear();
            db.SaveChanges();
        }

        AssertStored(collection, id, "{ Age: 5, Name: 'n', Home: { City: 'C', Zip: 'Z' }, Items: [] }");
    }

    [Fact]
    public void Reordering_an_owned_collection_is_saved_with_a_root_change()
    {
        var collection = database.CreateCollection<Person>();
        var id = Seed(collection, new Item { N = "i", Q = 1 }, new Item { N = "j", Q = 2 });

        {
            using var db = SingleEntityDbContext.Create(collection);
            var person = db.Entities.Single(p => p.Id == id);
            person.Items.Reverse();
            person.Name = "renamed";
            db.SaveChanges();
        }

        AssertStored(collection, id,
            "{ Age: 5, Name: 'renamed', Home: { City: 'C', Zip: 'Z' }, Items: [ { N: 'j', Q: 2 }, { N: 'i', Q: 1 } ] }");
    }

    [Fact]
    public void Updating_a_disconnected_entity_saves_its_owned_data()
    {
        var collection = database.CreateCollection<Person>();
        var id = Seed(collection);

        {
            using var db = SingleEntityDbContext.Create(collection);
            db.Update(new Person { Id = id, Name = "n", Age = 5, Home = new Address { City = "NewCity", Zip = "Z" } });
            db.SaveChanges();
        }

        AssertStored(collection, id, "{ Age: 5, Name: 'n', Home: { City: 'NewCity', Zip: 'Z' }, Items: [] }");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Marking_a_whole_disconnected_entity_modified_saves_removed_owned_data(bool useState)
    {
        var collection = database.CreateCollection<Person>(values: [useState]);
        var id = Seed(collection);

        {
            using var db = SingleEntityDbContext.Create(collection);
            MarkModified(db, new Person { Id = id, Name = "n", Age = 5 }, useState);
            db.SaveChanges();
        }

        AssertStored(collection, id, "{ Age: 5, Name: 'n', Home: null, Items: [] }");
    }

    [Fact]
    public void Updating_the_only_root_property_on_an_attached_stub_keeps_owned_data()
    {
        var collection = database.CreateCollection<Named>();
        var id = ObjectId.GenerateNewId();

        {
            using var db = SingleEntityDbContext.Create(collection);
            db.Entities.Add(new Named { Id = id, Name = "n", Home = new Address { City = "C", Zip = "Z" } });
            db.SaveChanges();
        }

        {
            using var db = SingleEntityDbContext.Create(collection);
            var stub = new Named { Id = id };
            db.Attach(stub);
            stub.Name = "renamed";
            db.SaveChanges();
        }

        AssertStored(collection, id, "{ Name: 'renamed', Home: { City: 'C', Zip: 'Z' } }");
    }

    [Fact]
    public void Updating_a_disconnected_entity_with_no_root_properties_saves_removed_owned_data()
    {
        var collection = database.CreateCollection<Cart>();
        var id = ObjectId.GenerateNewId();

        {
            using var db = SingleEntityDbContext.Create(collection);
            db.Entities.Add(new Cart { Id = id, Items = [new Item { N = "i", Q = 1 }] });
            db.SaveChanges();
        }

        {
            using var db = SingleEntityDbContext.Create(collection);
            db.Update(new Cart { Id = id });
            db.SaveChanges();
        }

        AssertStored(collection, id, "{ Items: [] }");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_change_several_levels_deep_is_saved_without_rewriting_other_owned_data(bool reorder)
    {
        var collection = database.CreateCollection<Organization>(values: [reorder]);
        var id = ObjectId.GenerateNewId();

        {
            using var db = SingleEntityDbContext.Create(collection);
            db.Entities.Add(new Organization
            {
                Id = id,
                Name = "n",
                Office = new Office
                {
                    Desk = new Desk { Items = [new Item { N = "i", Q = 1 }, new Item { N = "j", Q = 2 }] }
                },
                Home = new Address { City = "C", Zip = "Z" }
            });
            db.SaveChanges();
        }

        {
            using var db1 = SingleEntityDbContext.Create(collection);
            using var db2 = SingleEntityDbContext.Create(collection);
            var organization1 = db1.Entities.Single(o => o.Id == id);
            var organization2 = db2.Entities.Single(o => o.Id == id);

            organization2.Home!.City = "NewCity";
            db2.SaveChanges();

            if (reorder)
            {
                organization1.Office.Desk.Items.Reverse();
                organization1.Name = "renamed";
            }
            else
            {
                organization1.Office.Desk.Items[1].Q = 3;
            }

            db1.SaveChanges();
        }

        var expected = reorder
            ? "{ Name: 'renamed', Home: { City: 'NewCity', Zip: 'Z' }, "
              + "Office: { Desk: { Items: [ { N: 'j', Q: 2 }, { N: 'i', Q: 1 } ] } } }"
            : "{ Name: 'n', Home: { City: 'NewCity', Zip: 'Z' }, "
              + "Office: { Desk: { Items: [ { N: 'i', Q: 1 }, { N: 'j', Q: 3 } ] } } }";
        var actual = collection.Database
            .GetCollection<BsonDocument>(collection.CollectionNamespace.CollectionName)
            .Find(Builders<BsonDocument>.Filter.Eq("_id", id))
            .Single();
        actual.Remove("_id");
        Assert.Equal(
            BsonDocument.Parse(expected).Elements.OrderBy(e => e.Name),
            actual.Elements.OrderBy(e => e.Name));
    }

    [Fact]
    public void Updating_a_disconnected_derived_entity_with_a_row_version_saves_removed_owned_data()
    {
        var collection = database.CreateCollection<Animal>();
        var id = ObjectId.GenerateNewId();
        Action<ModelBuilder> model = mb =>
        {
            mb.Entity<Animal>().Property(a => a.Version).IsRowVersion();
            mb.Entity<Dog>();
        };

        {
            using var db = SingleEntityDbContext.Create(collection, model);
            db.Entities.Add(new Dog { Id = id, Name = "n", Home = new Address { City = "C", Zip = "Z" } });
            db.SaveChanges();
        }

        {
            using var db = SingleEntityDbContext.Create(collection, model);
            db.Update(new Dog { Id = id, Name = "n", Version = 1 });
            db.SaveChanges();
        }

        var actual = collection.Database
            .GetCollection<BsonDocument>(collection.CollectionNamespace.CollectionName)
            .Find(Builders<BsonDocument>.Filter.Eq("_id", id))
            .Single();
        Assert.Equal(BsonNull.Value, actual["Home"]);
        Assert.Equal(2, actual["_version"].ToInt64());
    }

    [Fact]
    public void Retrying_a_failed_owned_data_save_keeps_a_concurrent_change_to_other_owned_data()
    {
        var collection = database.CreateCollection<Person>();
        var id = Seed(collection);
        var idFilter = Builders<Person>.Filter.Eq(p => p.Id, id);

        {
            using var db1 = SingleEntityDbContext.Create(collection,
                mb => mb.Entity<Person>().Property(p => p.Age).IsConcurrencyToken());
            var person = db1.Entities.Single(p => p.Id == id);
            person.Home!.City = "NewCity";

            collection.UpdateOne(idFilter, Builders<Person>.Update.Set(p => p.Age, 6));
            Assert.Throws<DbUpdateConcurrencyException>(() => db1.SaveChanges());
            collection.UpdateOne(idFilter, Builders<Person>.Update.Set(p => p.Age, 5));

            using var db2 = SingleEntityDbContext.Create(collection);
            db2.Entities.Single(p => p.Id == id).Items[0].Q = 2;
            db2.SaveChanges();

            db1.SaveChanges();
        }

        AssertStored(collection, id, "{ Age: 5, Name: 'n', Home: { City: 'NewCity', Zip: 'Z' }, Items: [ { N: 'i', Q: 2 } ] }");
    }

    [Fact]
    public void A_save_after_a_renumbering_save_keeps_a_concurrent_change_to_owned_data()
    {
        var collection = database.CreateCollection<Person>();
        var id = Seed(collection, new Item { N = "i", Q = 1 }, new Item { N = "j", Q = 2 });

        {
            using var db1 = SingleEntityDbContext.Create(collection);
            var person = db1.Entities.Single(p => p.Id == id);
            person.Items.RemoveAt(0);
            db1.SaveChanges();

            using var db2 = SingleEntityDbContext.Create(collection);
            db2.Entities.Single(p => p.Id == id).Items[0].Q = 9;
            db2.SaveChanges();

            person.Name = "renamed";
            db1.SaveChanges();
        }

        AssertStored(collection, id, "{ Age: 5, Name: 'renamed', Home: { City: 'C', Zip: 'Z' }, Items: [ { N: 'j', Q: 9 } ] }");
    }

    [Fact]
    public void Updating_a_root_property_with_untracked_owned_data_fails_before_writing()
    {
        var collection = database.CreateCollection<Person>();
        var id = Seed(collection);

        {
            using var db = SingleEntityDbContext.Create(collection);
            var stub = new Person { Id = id, Name = "n", Age = 5, Home = new Address { City = "Other", Zip = "Other" } };
            db.Entry(stub).State = EntityState.Unchanged; // Does not track Home
            stub.Name = "renamed";

            Assert.ThrowsAny<Exception>(() => db.SaveChanges());
        }

        AssertStored(collection, id, "{ Age: 5, Name: 'n', Home: { City: 'C', Zip: 'Z' }, Items: [ { N: 'i', Q: 1 } ] }");
    }

    private static void MarkModified(DbContext db, Person person, bool useState)
    {
        if (useState)
        {
            db.Entry(person).State = EntityState.Modified;
        }
        else
        {
            db.Update(person);
        }
    }

    private static ObjectId Seed(IMongoCollection<Person> collection, params Item[] items)
    {
        using var db = SingleEntityDbContext.Create(collection);
        var person = new Person
        {
            Id = ObjectId.GenerateNewId(),
            Name = "n",
            Age = 5,
            Home = new Address { City = "C", Zip = "Z" },
            Items = items.Length > 0 ? [.. items] : [new Item { N = "i", Q = 1 }]
        };

        db.Entities.Add(person);
        db.SaveChanges();
        return person.Id;
    }

    private static void AssertStored<T>(IMongoCollection<T> collection, ObjectId id, string expectedJson)
    {
        var actual = collection.Database
            .GetCollection<BsonDocument>(collection.CollectionNamespace.CollectionName)
            .Find(Builders<BsonDocument>.Filter.Eq("_id", id))
            .Single();
        actual.Remove("_id");

        Assert.Equal(BsonDocument.Parse(expectedJson), actual);
    }

    private class Person
    {
        public ObjectId Id { get; set; }
        public string Name { get; set; } = null!;
        public int Age { get; set; }
        public Address? Home { get; set; }
        public List<Item> Items { get; set; } = [];
    }

    private class Organization
    {
        public ObjectId Id { get; set; }
        public string Name { get; set; } = null!;
        public Office Office { get; set; } = null!;
        public Address? Home { get; set; }
    }

    private class Office
    {
        public Desk Desk { get; set; } = null!;
    }

    private class Desk
    {
        public List<Item> Items { get; set; } = [];
    }

    private class Animal
    {
        public ObjectId Id { get; set; }
        public string Name { get; set; } = null!;
        public long Version { get; set; }
    }

    private class Dog : Animal
    {
        public Address? Home { get; set; }
    }

    private class Named
    {
        public ObjectId Id { get; set; }
        public string Name { get; set; } = null!;
        public Address? Home { get; set; }
    }

    private class Cart
    {
        public ObjectId Id { get; set; }
        public List<Item> Items { get; set; } = [];
    }

    private class Address
    {
        public string City { get; set; } = null!;
        public string Zip { get; set; } = null!;
    }

    private class Item
    {
        public string N { get; set; } = null!;
        public int Q { get; set; }
    }
}
