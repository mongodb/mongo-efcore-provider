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
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.Infrastructure;
using MongoDB.EntityFrameworkCore.UnitTests.TestUtilities;

namespace MongoDB.EntityFrameworkCore.UnitTests.Infrastructure;

/// <summary>
/// The generated Queryable Encryption schema must describe the documents the provider actually stores:
/// one schema per collection (not per entity type) and the stored BSON type (not the CLR type).
/// </summary>
public static class QueryableEncryptionSchemaMappingTests
{
    private static readonly Guid Key1 = new("00000001-2222-3333-4444-555555555555");
    private static readonly Guid Key2 = new("00000002-2222-3333-4444-555555555555");

    public enum Kind { Domestic, Wild }

    class Animal
    {
        public ObjectId _id { get; set; }
        public string Secret { get; set; }
        public Kind Kind { get; set; }
        public Kind? OptionalKind { get; set; }
        public string Number { get; set; }
        public Home Home { get; set; }
    }

    class Home
    {
        public string Street { get; set; }
    }

    class Dog : Animal
    {
        public string DogSecret { get; set; }
        public Kennel Kennel { get; set; }
    }

    class Cat : Animal
    {
        public string CatSecret { get; set; }
        public int Lives { get; set; }
        public Basket Basket { get; set; }
        public List<Basket> Baskets { get; set; }
    }

    class Kennel
    {
        public string Code { get; set; }
    }

    class Basket
    {
        public int Code { get; set; }
    }

    private static List<BsonDocument> Fields(Action<ModelBuilder> configure)
    {
        using var db = SingleEntityDbContext.Create<Animal>(mb =>
        {
            mb.Entity<Animal>().ToCollection("Animals");
            configure(mb);
        });
        var schemas = QueryableEncryptionSchemaGenerator.GenerateSchemas(db.Model);
        return Assert.Single(schemas, s => s.Key == "Animals").Value["fields"]
            .AsBsonArray.Select(f => f.AsBsonDocument).ToList();
    }

    private static string[] Paths(Action<ModelBuilder> configure)
        => Fields(configure).Select(f => f["path"].AsString).Order().ToArray();

    [Fact]
    public static void Tph_encrypted_property_on_base_type()
        => Assert.Equal(["Secret"], Paths(mb =>
        {
            mb.Entity<Animal>().Property(p => p.Secret).IsEncryptedForEquality(Key1);
            mb.Entity<Dog>();
        }));

    [Fact]
    public static void Tph_encrypted_property_on_one_derived_type()
        => Assert.Equal(["DogSecret"], Paths(mb =>
        {
            mb.Entity<Dog>().Property(p => p.DogSecret).IsEncryptedForEquality(Key1);
            mb.Entity<Cat>();
        }));

    [Fact]
    public static void Tph_encrypted_properties_on_sibling_derived_types()
        => Assert.Equal(["CatSecret", "DogSecret"], Paths(mb =>
        {
            mb.Entity<Dog>().Property(p => p.DogSecret).IsEncryptedForEquality(Key1);
            mb.Entity<Cat>().Property(p => p.CatSecret).IsEncryptedForEquality(Key2);
        }));

    [Fact]
    public static void Tph_encrypted_properties_on_base_and_derived_types()
        => Assert.Equal(["DogSecret", "Secret"], Paths(mb =>
        {
            mb.Entity<Animal>().Property(p => p.Secret).IsEncryptedForEquality(Key1);
            mb.Entity<Dog>().Property(p => p.DogSecret).IsEncryptedForEquality(Key2);
        }));

    [Fact]
    public static void Tph_sibling_types_sharing_an_identically_encrypted_element_are_merged()
        => Assert.Equal(["Shared"], Paths(mb =>
        {
            mb.Entity<Dog>().Property(p => p.DogSecret).HasElementName("Shared").IsEncryptedForEquality(Key1);
            mb.Entity<Cat>().Property(p => p.CatSecret).HasElementName("Shared").IsEncryptedForEquality(Key1);
        }));

    [Fact]
    public static void Tph_sibling_types_encrypting_a_shared_element_differently_is_rejected_by_model_validation()
    {
        using var db = SingleEntityDbContext.Create<Animal>(mb =>
        {
            mb.Entity<Animal>().ToCollection("Animals");
            mb.Entity<Dog>().Property(p => p.DogSecret).HasElementName("Shared").IsEncryptedForEquality(Key1);
            mb.Entity<Cat>().Property(p => p.CatSecret).HasElementName("Shared").IsEncryptedForEquality(Key2);
        });

        var exception = Assert.Throws<InvalidOperationException>(() => db.Model);
        Assert.Contains("'Shared'", exception.Message);
        Assert.Contains("'Animals'", exception.Message);
    }

    [Fact]
    public static void Tph_sibling_type_with_unencrypted_property_of_same_stored_type_on_encrypted_element_is_accepted()
        => Assert.Equal(["Shared"], Paths(mb =>
        {
            mb.Entity<Dog>().Property(p => p.DogSecret).HasElementName("Shared").IsEncryptedForEquality(Key1);
            mb.Entity<Cat>().Property(p => p.CatSecret).HasElementName("Shared");
        }));

    [Fact]
    public static void Tph_sibling_type_with_unencrypted_property_of_other_stored_type_on_encrypted_element_is_rejected_by_model_validation()
    {
        using var db = SingleEntityDbContext.Create<Animal>(mb =>
        {
            mb.Entity<Animal>().ToCollection("Animals");
            mb.Entity<Dog>().Property(p => p.DogSecret).HasElementName("Shared").IsEncryptedForEquality(Key1);
            mb.Entity<Cat>().Property(p => p.Lives).HasElementName("Shared");
        });

        var exception = Assert.Throws<InvalidOperationException>(() => db.Model);
        Assert.Contains(nameof(Cat.Lives), exception.Message);
        Assert.Contains("'int'", exception.Message);
        Assert.Contains("'string'", exception.Message);
        Assert.Contains("'Animals'", exception.Message);
    }

    [Fact]
    public static void Tph_sibling_owned_types_with_different_stored_types_on_encrypted_element_is_rejected_by_model_validation()
    {
        using var db = SingleEntityDbContext.Create<Animal>(mb =>
        {
            mb.Entity<Animal>().ToCollection("Animals");
            mb.Entity<Dog>().OwnsOne(p => p.Kennel, k =>
            {
                k.HasElementName("Shelter");
                k.Property(p => p.Code).IsEncryptedForEquality(Key1);
            });
            mb.Entity<Cat>().OwnsOne(p => p.Basket, b => b.HasElementName("Shelter"));
        });

        var exception = Assert.Throws<InvalidOperationException>(() => db.Model);
        Assert.Contains(nameof(Basket), exception.Message);
        Assert.Contains("'Animals'", exception.Message);
    }

    [Theory]
    [InlineData(false, "object")]
    [InlineData(true, "array")]
    public static void Tph_sibling_type_with_owned_type_on_encrypted_property_element_is_rejected_by_model_validation(
        bool isCollection, string storedType)
    {
        using var db = SingleEntityDbContext.Create<Animal>(mb =>
        {
            mb.Entity<Animal>().ToCollection("Animals");
            mb.Entity<Dog>().Property(p => p.DogSecret).HasElementName("Shared").IsEncryptedForEquality(Key1);
            MapBasket(mb, isCollection, "Shared");
        });

        AssertStoredTypeConflict(db, isCollection, storedType, "string");
    }

    [Fact]
    public static void Tph_sibling_type_with_owned_collection_on_encrypted_owned_entity_element_is_rejected_by_model_validation()
    {
        using var db = SingleEntityDbContext.Create<Animal>(mb =>
        {
            mb.Entity<Animal>().ToCollection("Animals");
            mb.Entity<Dog>().OwnsOne(p => p.Kennel, k => k.HasElementName("Shared"));
            mb.Entity<Dog>().OwnsOne(p => p.Kennel).IsEncrypted(Key1);
            MapBasket(mb, isCollection: true, "Shared");
        });

        AssertStoredTypeConflict(db, isCollection: true, "array", "object");
    }

    [Fact]
    public static void Tph_sibling_type_with_unencrypted_owned_entity_on_encrypted_owned_entity_element_is_accepted()
        => Assert.Equal(["Shared"], Paths(mb =>
        {
            mb.Entity<Dog>().OwnsOne(p => p.Kennel, k => k.HasElementName("Shared"));
            mb.Entity<Dog>().OwnsOne(p => p.Kennel).IsEncrypted(Key1);
            MapBasket(mb, isCollection: false, "Shared");
        }));

    [Fact]
    public static void Tph_sibling_type_with_owned_collection_containing_an_encrypted_element_is_rejected_by_model_validation()
    {
        using var db = SingleEntityDbContext.Create<Animal>(mb =>
        {
            mb.Entity<Animal>().ToCollection("Animals");
            mb.Entity<Dog>().OwnsOne(p => p.Kennel, k =>
            {
                k.HasElementName("Shared");
                k.Property(p => p.Code).IsEncryptedForEquality(Key1);
            });
            MapBasket(mb, isCollection: true, "Shared");
        });

        var exception = Assert.Throws<InvalidOperationException>(() => db.Model);
        Assert.Contains(nameof(Cat.Baskets), exception.Message);
        Assert.Contains("'Shared.Code'", exception.Message);
        Assert.Contains("'Animals'", exception.Message);
    }

    [Fact]
    public static void Tph_sibling_type_with_scalar_where_an_encrypted_element_is_nested_is_accepted()
        => Assert.Equal(["Shared.Code"], Paths(mb =>
        {
            mb.Entity<Dog>().OwnsOne(p => p.Kennel, k =>
            {
                k.HasElementName("Shared");
                k.Property(p => p.Code).IsEncryptedForEquality(Key1);
            });
            mb.Entity<Cat>().Property(p => p.CatSecret).HasElementName("Shared");
        }));

    private static void MapBasket(ModelBuilder mb, bool isCollection, string elementName)
    {
        if (isCollection)
        {
            mb.Entity<Cat>().Ignore(p => p.Basket).OwnsMany(p => p.Baskets, b => b.HasElementName(elementName));
        }
        else
        {
            mb.Entity<Cat>().Ignore(p => p.Baskets).OwnsOne(p => p.Basket, b => b.HasElementName(elementName));
        }
    }

    private static void AssertStoredTypeConflict(DbContext db, bool isCollection, string storedType, string encryptedType)
    {
        var exception = Assert.Throws<InvalidOperationException>(() => db.Model);
        Assert.Contains(isCollection ? nameof(Cat.Baskets) : nameof(Cat.Basket), exception.Message);
        Assert.Contains($"'{storedType}'", exception.Message);
        Assert.Contains($"'{encryptedType}'", exception.Message);
        Assert.Contains("'Animals'", exception.Message);
    }

    [Fact]
    public static void Tph_sibling_types_sharing_a_data_key_between_elements_is_rejected_by_model_validation()
    {
        var exception = Assert.Throws<InvalidOperationException>(() => Fields(mb =>
        {
            mb.Entity<Dog>().Property(p => p.DogSecret).IsEncryptedForEquality(Key1);
            mb.Entity<Cat>().Property(p => p.CatSecret).IsEncryptedForEquality(Key1);
        }));

        Assert.Contains("already been used", exception.Message);
    }

    [Fact]
    public static void Tph_encrypted_owned_navigation_on_base_type_is_declared_once()
        => Assert.Equal(["Home"], Paths(mb =>
        {
            mb.Entity<Animal>().OwnsOne(p => p.Home).IsEncrypted(Key1);
            mb.Entity<Dog>();
        }));

    [Fact]
    public static void Enum_converted_to_string_is_declared_as_string()
        => Assert.Equal("string", Assert.Single(Fields(mb =>
            mb.Entity<Animal>().Property(p => p.Kind).HasConversion<string>().IsEncryptedForEquality(Key1)))["bsonType"].AsString);

    [Fact]
    public static void Nullable_enum_converted_to_string_is_declared_as_string()
        => Assert.Equal("string", Assert.Single(Fields(mb =>
            mb.Entity<Animal>().Property(p => p.OptionalKind).HasConversion<string>().IsEncryptedForEquality(Key1)))["bsonType"].AsString);

    [Fact]
    public static void Enum_converted_with_explicit_converter_is_declared_as_string()
        => Assert.Equal("string", Assert.Single(Fields(mb =>
            mb.Entity<Animal>().Property(p => p.Kind).HasConversion(k => k.ToString(), s => Enum.Parse<Kind>(s))
                .IsEncryptedForEquality(Key1)))["bsonType"].AsString);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public static void Enum_converted_to_string_is_declared_as_string_before_the_model_is_finalized(bool explicitConverter)
    {
        BsonDocument? field = null;
        using var db = SingleEntityDbContext.Create<Animal>(mb =>
        {
            var kind = mb.Entity<Animal>().ToCollection("Animals").Property(p => p.Kind).IsEncryptedForEquality(Key1);
            _ = explicitConverter
                ? kind.HasConversion(k => k.ToString(), s => Enum.Parse<Kind>(s))
                : kind.HasConversion<string>();
            field = QueryableEncryptionSchemaGenerator.GenerateSchemas(mb.Model)["Animals"]["fields"][0].AsBsonDocument;
        });

        _ = db.Model;
        Assert.Equal("string", field!["bsonType"].AsString);
    }

    [Fact]
    public static void Range_on_string_converted_to_int_is_accepted_and_declared_as_int()
        => Assert.Equal("int", Assert.Single(Fields(mb =>
            mb.Entity<Animal>().Property(p => p.Number).HasConversion(s => int.Parse(s), i => i.ToString())
                .IsEncryptedForRange("0", "100", Key1)))["bsonType"].AsString);

    [Fact]
    public static void Range_on_enum_converted_to_string_is_rejected_by_model_validation()
    {
        using var db = SingleEntityDbContext.Create<Animal>(mb =>
            mb.Entity<Animal>().Property(p => p.Kind).HasConversion<string>()
                .IsEncryptedForRange(Kind.Domestic, Kind.Wild, Key1));

        Assert.Throws<InvalidOperationException>(() => db.Model);
    }
}
