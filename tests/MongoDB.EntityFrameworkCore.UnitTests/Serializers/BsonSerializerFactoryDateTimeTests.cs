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
using Microsoft.EntityFrameworkCore.Metadata;
using MongoDB.Bson.Serialization.Serializers;
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.Metadata.Conventions;
using MongoDB.EntityFrameworkCore.Serializers;

namespace MongoDB.EntityFrameworkCore.UnitTests.Serializers;

public class BsonSerializerFactoryDateTimeTests
{
    private class Entity
    {
        public int Id { get; set; }
        public DateTime When { get; set; }
        public DateTime? MaybeWhen { get; set; }
        public List<DateTime> Whens { get; set; } = [];
        public DateTime[] WhenArray { get; set; } = [];
        public List<DateTime?> MaybeWhens { get; set; } = [];
    }

    private static IReadOnlyEntityType Model(Action<ModelBuilder>? configure = null)
    {
        var builder = new ModelBuilder(MongoConventionSetBuilder.Build());
        builder.Entity<Entity>();
        configure?.Invoke(builder);
        return builder.Model.FindEntityType(typeof(Entity))!;
    }

    [Fact]
    public void Default_factory_returns_the_validating_serializer_for_DateTime_and_its_wrappers()
    {
        var entityType = Model();
        var factory = new BsonSerializerFactory();

        Assert.IsType<UtcDateTimeSerializer>(factory.CreateTypeSerializer(entityType.FindProperty("When")!));
        Assert.IsType<NullableSerializer<DateTime>>(factory.CreateTypeSerializer(entityType.FindProperty("MaybeWhen")!));
        Assert.IsType<UtcDateTimeSerializer>(factory.CreateTypeSerializer(typeof(DateTime)));
        Assert.Contains(nameof(UtcDateTimeSerializer), ElementSerializerTypeNames(factory, entityType, "Whens"));
        Assert.Contains(nameof(UtcDateTimeSerializer), ElementSerializerTypeNames(factory, entityType, "WhenArray"));
    }

    // The driver's collection and array serializers expose their element serializer as "ItemSerializer"; if a driver
    // version names it differently, print the serializer's property names once and use the right one here.
    private static IEnumerable<string> ElementSerializerTypeNames(
        BsonSerializerFactory factory, IReadOnlyEntityType entityType, string propertyName)
    {
        var serializer = factory.CreateTypeSerializer(entityType.FindProperty(propertyName)!);
        return serializer.GetType().GetProperties()
            .Where(p => p.Name == "ItemSerializer")
            .Select(p => p.GetValue(serializer)!.GetType().Name);
    }

    [Fact]
    public void Opt_out_returns_the_driver_serializers_unchanged()
    {
        var entityType = Model();
        var factory = new BsonSerializerFactory(() => true);

        Assert.True(factory.AllowNonUtcDateTimes);
        Assert.Same(DateTimeSerializer.Instance, factory.CreateTypeSerializer(entityType.FindProperty("When")!));
        Assert.Same(DateTimeSerializer.Instance, factory.CreateTypeSerializer(typeof(DateTime)));

        var nullable = Assert.IsType<NullableSerializer<DateTime>>(factory.CreateTypeSerializer(entityType.FindProperty("MaybeWhen")!));
        Assert.Same(DateTimeSerializer.Instance, nullable.ValueSerializer);

        Assert.Equal([nameof(DateTimeSerializer)], ElementSerializerTypeNames(factory, entityType, "Whens"));
        Assert.Equal([nameof(DateTimeSerializer)], ElementSerializerTypeNames(factory, entityType, "WhenArray"));

        // The elements get the driver's own serializer, whatever the property.
        Assert.Same(DateTimeSerializer.Instance, ElementSerializer(factory, entityType, "Whens"));
        Assert.Same(DateTimeSerializer.Instance, ElementSerializer(factory, entityType, "WhenArray"));
        var nullableElement = Assert.IsType<NullableSerializer<DateTime>>(ElementSerializer(factory, entityType, "MaybeWhens"));
        Assert.Same(DateTimeSerializer.Instance, nullableElement.ValueSerializer);
    }

    private static object ElementSerializer(BsonSerializerFactory factory, IReadOnlyEntityType entityType, string propertyName)
    {
        var serializer = factory.CreateTypeSerializer(entityType.FindProperty(propertyName)!);
        return Assert.Single(serializer.GetType().GetProperties(), p => p.Name == "ItemSerializer").GetValue(serializer)!;
    }

    public static TheoryData<string, object> NonUtcCollections
        => new()
        {
            {"Whens", new List<DateTime> {DateTime.UtcNow, new(2008, 10, 24, 12, 0, 0, DateTimeKind.Unspecified)}},
            {"WhenArray", new[] {new DateTime(2008, 10, 24, 12, 0, 0, DateTimeKind.Local)}},
            {"MaybeWhens", new List<DateTime?> {null, new DateTime(2008, 10, 24, 12, 0, 0, DateTimeKind.Unspecified)}}
        };

    [Theory]
    [MemberData(nameof(NonUtcCollections))]
    public void Collection_and_array_elements_name_the_property_when_rejecting(string propertyName, object value)
    {
        var entityType = Model();
        var serializer = new BsonSerializerFactory().CreateTypeSerializer(entityType.FindProperty(propertyName)!);

        var exception = Assert.Throws<InvalidOperationException>(() => Serialize(serializer, value));
        Assert.StartsWith($"Cannot write DateTime for property 'Entity.{propertyName}' with Kind=", exception.Message);

        // The opt-out writes them, through the host's time zone as before.
        Serialize(new BsonSerializerFactory(() => true).CreateTypeSerializer(entityType.FindProperty(propertyName)!), value);
    }

    [Fact]
    public void Opt_out_converter_property_with_DateTime_provider_type_uses_the_driver_serializer()
    {
        using var db = new ConverterContext();
        var property = db.Model.FindEntityType(typeof(Entity))!.FindProperty("When")!;

        var lenient = new BsonSerializerFactory(() => true).CreateTypeSerializer(property);
        var strict = new BsonSerializerFactory().CreateTypeSerializer(property);

        Assert.Equal([nameof(DateTimeSerializer)], InnerSerializerTypeNames(lenient));
        Assert.Equal([nameof(UtcDateTimeSerializer)], InnerSerializerTypeNames(strict));
    }

    // ValueConverterSerializer keeps the provider type's serializer in a private field.
    private static IEnumerable<string> InnerSerializerTypeNames(MongoDB.Bson.Serialization.IBsonSerializer serializer)
        => serializer.GetType().GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            .Where(f => typeof(MongoDB.Bson.Serialization.IBsonSerializer).IsAssignableFrom(f.FieldType))
            .Select(f => f.GetValue(serializer)!.GetType().Name);

    [Fact]
    public void Default_factory_does_not_allow_non_utc()
        => Assert.False(new BsonSerializerFactory().AllowNonUtcDateTimes);

    [Fact]
    public void Opt_out_is_read_each_time_not_captured_at_construction()
    {
        var allow = false;
        var factory = new BsonSerializerFactory(() => allow);
        Assert.IsType<UtcDateTimeSerializer>(factory.CreateTypeSerializer(typeof(DateTime)));

        allow = true;
        Assert.Same(DateTimeSerializer.Instance, factory.CreateTypeSerializer(typeof(DateTime)));
    }

    [Fact]
    public void Local_kind_property_gets_a_serializer_that_accepts_Local()
    {
        var entityType = Model(b => b.Entity<Entity>().Property(e => e.When).HasDateTimeKind(DateTimeKind.Local));
        var serializer = new BsonSerializerFactory().CreateTypeSerializer(entityType.FindProperty("When")!);

        var local = DateTime.SpecifyKind(new DateTime(2008, 10, 24, 12, 0, 0), DateTimeKind.Local);
        var document = new MongoDB.Bson.BsonDocument();
        using var writer = new MongoDB.Bson.IO.BsonDocumentWriter(document);
        writer.WriteStartDocument();
        writer.WriteName("v");
        serializer.Serialize(MongoDB.Bson.Serialization.BsonSerializationContext.CreateRoot(writer), default, local);
        writer.WriteEndDocument();

        Assert.Equal(local.ToUniversalTime(), document["v"].ToUniversalTime());
    }

    [Fact]
    public void Scalar_nullable_DateTime_rejects_Unspecified_and_writes_null()
    {
        var entityType = Model();
        var serializer = new BsonSerializerFactory().CreateTypeSerializer(entityType.FindProperty("MaybeWhen")!);

        var exception = Assert.Throws<InvalidOperationException>(
            () => Serialize(serializer, new DateTime(2008, 10, 24, 12, 0, 0, DateTimeKind.Unspecified)));
        Assert.StartsWith("Cannot write DateTime for property 'Entity.MaybeWhen' with Kind=Unspecified", exception.Message);

        Assert.True(Serialize(serializer, null!)["v"].IsBsonNull);
        Assert.True(Serialize(serializer, DateTime.UtcNow)["v"].IsBsonDateTime);
    }

    [Fact]
    public void Local_kind_nullable_property_accepts_Local_and_rejects_Unspecified()
    {
        var entityType = Model(b => b.Entity<Entity>().Property(e => e.MaybeWhen).HasDateTimeKind(DateTimeKind.Local));
        var serializer = new BsonSerializerFactory().CreateTypeSerializer(entityType.FindProperty("MaybeWhen")!);

        var local = new DateTime(2008, 10, 24, 12, 0, 0, DateTimeKind.Local);
        Assert.Equal(local.ToUniversalTime(), Serialize(serializer, local)["v"].ToUniversalTime());

        Assert.Throws<InvalidOperationException>(
            () => Serialize(serializer, new DateTime(2008, 10, 24, 12, 0, 0, DateTimeKind.Unspecified)));
    }

    [Fact]
    public void Property_with_a_String_representation_still_validates()
    {
        // UtcDateTimeSerializer must stay IRepresentationConfigurable, or the representation is silently dropped.
        var entityType = Model(b => b.Entity<Entity>().Property(e => e.When).HasBsonRepresentation(MongoDB.Bson.BsonType.String));
        var serializer = new BsonSerializerFactory().CreateTypeSerializer(entityType.FindProperty("When")!);

        Assert.Throws<InvalidOperationException>(
            () => Serialize(serializer, new DateTime(2008, 10, 24, 12, 0, 0, DateTimeKind.Unspecified)));

        var written = Serialize(serializer, new DateTime(2008, 10, 24, 12, 0, 0, DateTimeKind.Utc))["v"];
        Assert.True(written.IsString);
    }

    [Fact]
    public void NonValidating_never_wraps()
    {
        Assert.Same(DateTimeSerializer.Instance, BsonSerializerFactory.NonValidating.CreateTypeSerializer(typeof(DateTime)));
    }

    private static MongoDB.Bson.BsonDocument Serialize(MongoDB.Bson.Serialization.IBsonSerializer serializer, object value)
    {
        var document = new MongoDB.Bson.BsonDocument();
        using var writer = new MongoDB.Bson.IO.BsonDocumentWriter(document);
        writer.WriteStartDocument();
        writer.WriteName("v");
        serializer.Serialize(MongoDB.Bson.Serialization.BsonSerializationContext.CreateRoot(writer), default, value);
        writer.WriteEndDocument();
        return document;
    }

    [Fact]
    public void Converter_property_with_DateTime_provider_type_names_the_property_when_rejecting()
    {
        // A finalized runtime model is needed so that the property has a type mapping carrying the converter.
        using var db = new ConverterContext();
        var property = db.Model.FindEntityType(typeof(Entity))!.FindProperty("When")!;
        Assert.NotNull(property.FindTypeMapping()!.Converter);
        var unspecified = new DateTime(2008, 10, 24, 12, 0, 0, DateTimeKind.Unspecified);

        var strict = new BsonSerializerFactory().CreateTypeSerializer(property);
        var exception = Assert.Throws<InvalidOperationException>(() => Serialize(strict, unspecified));
        Assert.Contains("Entity.When", exception.Message);
        Assert.Contains("AllowNonUtcDateTimes", exception.Message);

        // Under the opt-out the provider type keeps using the plain driver serializer, exactly as before.
        var lenient = new BsonSerializerFactory(() => true).CreateTypeSerializer(property);
        Serialize(lenient, unspecified);
    }

    private class ConverterContext : DbContext
    {
        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder.UseMongoDB("mongodb://localhost:27017", "unit");

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<Entity>().Property(e => e.When).HasConversion(v => v.AddDays(1), v => v.AddDays(-1));
    }
}
