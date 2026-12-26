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
    [InlineData(CryptProvider.Mongocryptd, false)]
    [InlineData(CryptProvider.Mongocryptd, true)]
    [InlineData(CryptProvider.AutoEncryptSharedLibrary, false)]
    [InlineData(CryptProvider.AutoEncryptSharedLibrary, true)]
    public async Task Tph_with_encrypted_base_property_round_trips(CryptProvider cryptProvider, bool async)
    {
        var collectionName = TemporaryDatabaseFixture.CreateCollectionName(values: [cryptProvider, async]);
        var dataKeyId = CreateDataKey();

        await AssertRoundTrips(cryptProvider, async, collectionName, mb =>
            {
                mb.Entity<Animal>().ToCollection(collectionName).Property(p => p.Secret).IsEncryptedForEquality(dataKeyId);
                mb.Entity<Dog>();
            },
            new Dog { Secret = "bone", Breed = "Collie" },
            db => db.Animals.Where(a => a.Secret == "bone"),
            found => Assert.Equal("Collie", Assert.IsType<Dog>(found).Breed),
            "Secret");
    }

    [QueryableEncryptionTheory]
    [InlineData(CryptProvider.Mongocryptd, false)]
    [InlineData(CryptProvider.Mongocryptd, true)]
    [InlineData(CryptProvider.AutoEncryptSharedLibrary, false)]
    [InlineData(CryptProvider.AutoEncryptSharedLibrary, true)]
    public async Task Tph_with_encrypted_base_and_derived_properties_round_trips(CryptProvider cryptProvider, bool async)
    {
        var collectionName = TemporaryDatabaseFixture.CreateCollectionName(values: [cryptProvider, async]);
        var (baseDataKeyId, derivedDataKeyId) = (CreateDataKey(), CreateDataKey());

        await AssertRoundTrips(cryptProvider, async, collectionName, mb =>
            {
                mb.Entity<Animal>().ToCollection(collectionName).Property(p => p.Secret).IsEncryptedForEquality(baseDataKeyId);
                mb.Entity<Dog>().Property(p => p.Breed).IsEncryptedForEquality(derivedDataKeyId);
            },
            new Dog { Secret = "bone", Breed = "Collie" },
            db => db.Set<Dog>().Where(d => d.Breed == "Collie"),
            found => Assert.Equal("bone", found.Secret),
            "Secret", "Breed");
    }

    [QueryableEncryptionTheory]
    [InlineData(CryptProvider.Mongocryptd, false)]
    [InlineData(CryptProvider.Mongocryptd, true)]
    [InlineData(CryptProvider.AutoEncryptSharedLibrary, false)]
    [InlineData(CryptProvider.AutoEncryptSharedLibrary, true)]
    public async Task Tph_unencrypted_property_is_encrypted_when_a_sibling_type_encrypts_the_element(
        CryptProvider cryptProvider, bool async)
    {
        var collectionName = TemporaryDatabaseFixture.CreateCollectionName(values: [cryptProvider, async]);
        var dataKeyId = CreateDataKey();

        await AssertRoundTrips(cryptProvider, async, collectionName, mb =>
            {
                mb.Entity<Animal>().ToCollection(collectionName);
                mb.Entity<Dog>().Property(p => p.Breed).HasElementName("Shared").IsEncryptedForEquality(dataKeyId);
                mb.Entity<Cat>().Property(p => p.Colour).HasElementName("Shared");
            },
            new Cat { Secret = "fish", Colour = "Red" },
            db => db.Set<Cat>().Where(c => c.Colour == "Red"),
            found => Assert.Equal("Red", found.Colour),
            "Shared");
    }

    [QueryableEncryptionTheory]
    [InlineData(CryptProvider.Mongocryptd, false)]
    [InlineData(CryptProvider.Mongocryptd, true)]
    [InlineData(CryptProvider.AutoEncryptSharedLibrary, false)]
    [InlineData(CryptProvider.AutoEncryptSharedLibrary, true)]
    public async Task Tph_with_encrypted_base_property_can_be_queried_when_schema_mode_is_ignore(
        CryptProvider cryptProvider, bool async)
    {
        var collectionName = TemporaryDatabaseFixture.CreateCollectionName(values: [cryptProvider, async]);
        await using var db = CreateContext(cryptProvider, mb =>
        {
            mb.Entity<Animal>().ToCollection(collectionName).Property(p => p.Secret).IsEncryptedForEquality(Guid.NewGuid());
            mb.Entity<Dog>();
        }, QueryableEncryptionSchemaMode.Ignore);

        Assert.Empty(async ? await db.Animals.ToListAsync() : db.Animals.ToList());
    }

    [QueryableEncryptionTheory]
    [InlineData(CryptProvider.Mongocryptd, false, false)]
    [InlineData(CryptProvider.Mongocryptd, false, true)]
    [InlineData(CryptProvider.Mongocryptd, true, false)]
    [InlineData(CryptProvider.Mongocryptd, true, true)]
    [InlineData(CryptProvider.AutoEncryptSharedLibrary, false, false)]
    [InlineData(CryptProvider.AutoEncryptSharedLibrary, false, true)]
    [InlineData(CryptProvider.AutoEncryptSharedLibrary, true, false)]
    [InlineData(CryptProvider.AutoEncryptSharedLibrary, true, true)]
    public async Task Enum_converted_to_string_round_trips(CryptProvider cryptProvider, bool queryable, bool async)
    {
        var collectionName = TemporaryDatabaseFixture.CreateCollectionName(values: [cryptProvider, queryable, async]);
        var dataKeyId = CreateDataKey();

        await AssertRoundTrips(cryptProvider, async, collectionName, mb =>
            {
                var kind = mb.Entity<Animal>().ToCollection(collectionName).Property(p => p.Kind).HasConversion<string>();
                _ = queryable ? kind.IsEncryptedForEquality(dataKeyId) : kind.IsEncrypted(dataKeyId);
            },
            new Animal { Secret = "x", Kind = Kind.Wild },
            db => queryable ? db.Animals.Where(a => a.Kind == Kind.Wild) : db.Animals,
            found => Assert.Equal(Kind.Wild, found.Kind),
            "Kind");
    }

    [QueryableEncryptionTheory]
    [InlineData(CryptProvider.Mongocryptd, false)]
    [InlineData(CryptProvider.Mongocryptd, true)]
    [InlineData(CryptProvider.AutoEncryptSharedLibrary, false)]
    [InlineData(CryptProvider.AutoEncryptSharedLibrary, true)]
    public async Task Enum_converted_to_string_with_explicit_representation_round_trips(CryptProvider cryptProvider, bool async)
    {
        var collectionName = TemporaryDatabaseFixture.CreateCollectionName(values: [cryptProvider, async]);
        var dataKeyId = CreateDataKey();

        await AssertRoundTrips(cryptProvider, async, collectionName, mb =>
                mb.Entity<Animal>().ToCollection(collectionName).Property(p => p.Kind)
                    .HasConversion<string>().HasBsonRepresentation(BsonType.String).IsEncryptedForEquality(dataKeyId),
            new Animal { Secret = "x", Kind = Kind.Wild },
            db => db.Animals.Where(a => a.Kind == Kind.Wild),
            found => Assert.Equal(Kind.Wild, found.Kind),
            "Kind");
    }

    private async Task AssertRoundTrips<T>(
        CryptProvider cryptProvider,
        bool async,
        string collectionName,
        Action<ModelBuilder> model,
        Animal animal,
        Func<AnimalContext, IQueryable<T>> query,
        Action<T> assertFound,
        params string[] encryptedElements)
        where T : Animal
    {
        await using (var db = CreateContext(cryptProvider, model))
        {
            CreateEncryptedCollection(db, collectionName);
            db.Add(animal);
            _ = async ? await db.SaveChangesAsync() : db.SaveChanges();
        }

        foreach (var element in encryptedElements)
        {
            AssertStoredEncrypted(collectionName, element);
        }

        await using (var db = CreateContext(cryptProvider, model))
        {
            assertFound(async ? await query(db).SingleAsync() : query(db).Single());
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

    public class Cat : Animal
    {
        public string Colour { get; set; }
    }
}
