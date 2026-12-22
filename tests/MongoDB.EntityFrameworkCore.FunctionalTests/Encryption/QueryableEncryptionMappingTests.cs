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
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.Infrastructure;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Encryption;

/// <summary>
/// End-to-end Queryable Encryption for mappings where the entity type or CLR type differs from what is stored:
/// inheritance (several entity types in one collection) and value converters.
/// </summary>
[XUnitCollection("Encryption")]
public class QueryableEncryptionMappingTests(TemporaryDatabaseFixture database)
    : AutoEncryptionTestsBase(database)
{
    private readonly TemporaryDatabaseFixture _database = database;

    [QueryableEncryptionTheory]
    [InlineData(CryptProvider.Mongocryptd)]
    [InlineData(CryptProvider.AutoEncryptSharedLibrary)]
    public void Tph_with_encrypted_base_property_round_trips(CryptProvider cryptProvider)
    {
        var collectionName = TemporaryDatabaseFixture.CreateCollectionName(values: cryptProvider);
        var dataKeyId = CreateDataKey();
        Action<ModelBuilder> model = mb =>
        {
            mb.Entity<Animal>().ToCollection(collectionName).Property(p => p.Secret).IsEncryptedForEquality(dataKeyId);
            mb.Entity<Dog>();
        };

        using (var db = CreateContext(cryptProvider, model))
        {
            CreateEncryptedCollection(db, collectionName);
            db.Add(new Dog { Secret = "bone", Breed = "Collie" });
            db.SaveChanges();
        }

        AssertStoredEncrypted(collectionName, "Secret");

        using (var db = CreateContext(cryptProvider, model))
        {
            Assert.Equal("Collie", Assert.IsType<Dog>(db.Animals.Single(a => a.Secret == "bone")).Breed);
        }
    }

    [QueryableEncryptionTheory]
    [InlineData(CryptProvider.Mongocryptd, true)]
    [InlineData(CryptProvider.Mongocryptd, false)]
    [InlineData(CryptProvider.AutoEncryptSharedLibrary, true)]
    [InlineData(CryptProvider.AutoEncryptSharedLibrary, false)]
    public void Enum_converted_to_string_round_trips(CryptProvider cryptProvider, bool queryable)
    {
        var collectionName = TemporaryDatabaseFixture.CreateCollectionName(values: [cryptProvider, queryable]);
        var dataKeyId = CreateDataKey();
        Action<ModelBuilder> model = mb =>
        {
            var kind = mb.Entity<Animal>().ToCollection(collectionName).Property(p => p.Kind).HasConversion<string>();
            if (queryable)
            {
                kind.IsEncryptedForEquality(dataKeyId);
            }
            else
            {
                kind.IsEncrypted(dataKeyId);
            }
        };

        using (var db = CreateContext(cryptProvider, model))
        {
            CreateEncryptedCollection(db, collectionName);
            db.Add(new Animal { Secret = "x", Kind = Kind.Wild });
            db.SaveChanges();
        }

        AssertStoredEncrypted(collectionName, "Kind");

        using (var db = CreateContext(cryptProvider, model))
        {
            var found = queryable ? db.Animals.Single(a => a.Kind == Kind.Wild) : db.Animals.Single();
            Assert.Equal(Kind.Wild, found.Kind);
        }
    }

    [QueryableEncryptionTheory]
    [InlineData(CryptProvider.Mongocryptd)]
    [InlineData(CryptProvider.AutoEncryptSharedLibrary)]
    public void Tph_with_encrypted_base_property_can_be_queried_when_schema_mode_is_ignore(CryptProvider cryptProvider)
    {
        var collectionName = TemporaryDatabaseFixture.CreateCollectionName(values: cryptProvider);
        using var db = CreateContext(cryptProvider, mb =>
        {
            mb.Entity<Animal>().ToCollection(collectionName).Property(p => p.Secret).IsEncryptedForEquality(Guid.NewGuid());
            mb.Entity<Dog>();
        }, QueryableEncryptionSchemaMode.Ignore);

        Assert.Empty(db.Animals.ToList());
    }

    [QueryableEncryptionTheory]
    [InlineData(CryptProvider.Mongocryptd)]
    [InlineData(CryptProvider.AutoEncryptSharedLibrary)]
    public void Enum_converted_to_string_with_explicit_representation_round_trips(CryptProvider cryptProvider)
    {
        var collectionName = TemporaryDatabaseFixture.CreateCollectionName(values: cryptProvider);
        var dataKeyId = CreateDataKey();
        Action<ModelBuilder> model = mb => mb.Entity<Animal>().ToCollection(collectionName).Property(p => p.Kind)
            .HasConversion<string>().HasBsonRepresentation(BsonType.String).IsEncryptedForEquality(dataKeyId);

        using (var db = CreateContext(cryptProvider, model))
        {
            CreateEncryptedCollection(db, collectionName);
            db.Add(new Animal { Secret = "x", Kind = Kind.Wild });
            db.SaveChanges();
        }

        AssertStoredEncrypted(collectionName, "Kind");

        using (var db = CreateContext(cryptProvider, model))
        {
            Assert.Equal(Kind.Wild, db.Animals.Single(a => a.Kind == Kind.Wild).Kind);
        }
    }

    private void CreateEncryptedCollection(DbContext db, string collectionName)
        => _database.MongoDatabase.CreateCollection(collectionName, new CreateCollectionOptions
        {
            EncryptedFields = QueryableEncryptionSchemaGenerator.GenerateSchemas(db.Model)[collectionName]
        });

    private void AssertStoredEncrypted(string collectionName, string element)
    {
        // The fixture's client has no encryption configured so this sees what the server holds.
        var raw = _database.MongoDatabase.GetCollection<BsonDocument>(collectionName)
            .Find(FilterDefinition<BsonDocument>.Empty).Single();
        Assert.Equal(BsonBinarySubType.Encrypted, raw[element].AsBsonBinaryData.SubType);
    }

    private AnimalContext CreateContext(
        CryptProvider cryptProvider,
        Action<ModelBuilder> model,
        QueryableEncryptionSchemaMode schemaMode = QueryableEncryptionSchemaMode.ApplyToClient)
    {
        var mongoOptions = new MongoOptionsExtension()
            .WithClientSettings(_database.Client.Settings)
            .WithDatabaseName(_database.MongoDatabase.DatabaseNamespace.DatabaseName)
            .WithKeyVaultNamespace(KeyVaultNamespace)
            .WithKmsProviders(KmsProviders)
            .WithQueryableEncryptionSchemaMode(schemaMode)
            .WithCryptProvider(cryptProvider, Environment.GetEnvironmentVariable(
                cryptProvider == CryptProvider.Mongocryptd ? "MONGODB_BINARIES" : "CRYPT_SHARED_LIB_PATH"));

        return new AnimalContext(new DbContextOptionsBuilder<AnimalContext>()
            .UseMongoDB(mongoOptions)
            .ReplaceService<IModelCacheKeyFactory, IgnoreCacheKeyFactory>()
            .ConfigureWarnings(x => x.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning))
            .Options, model);
    }

    public class AnimalContext(DbContextOptions options, Action<ModelBuilder> model) : DbContext(options)
    {
        public DbSet<Animal> Animals { get; set; }

        protected override void OnModelCreating(ModelBuilder mb)
        {
            base.OnModelCreating(mb);
            model(mb);
        }
    }

    public enum Kind { Domestic, Wild }

    public class Animal
    {
        public ObjectId Id { get; set; }
        public string Secret { get; set; }
        public Kind Kind { get; set; }
    }

    public class Dog : Animal
    {
        public string Breed { get; set; }
    }
}
