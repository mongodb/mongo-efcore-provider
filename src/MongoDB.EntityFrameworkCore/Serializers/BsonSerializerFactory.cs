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
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Options;
using MongoDB.Bson.Serialization.Serializers;
using MongoDB.EntityFrameworkCore.Metadata;

namespace MongoDB.EntityFrameworkCore.Serializers;

/// <summary>
/// Provides the correct <see cref="IBsonSerializer"/> for a given entity, property or CLR type.
/// </summary>
public sealed class BsonSerializerFactory
{
    private static readonly Type[] SupportedDictionaryTypes =
        [typeof(Dictionary<,>), typeof(IDictionary<,>), typeof(IReadOnlyDictionary<,>), typeof(ReadOnlyDictionary<,>)];

    private static bool SupportsDictionary(Type type)
        => type.IsGenericType && SupportedDictionaryTypes.Contains(type.GetGenericTypeDefinition());

    private static readonly BinaryVectorSerializer<BinaryVectorFloat32, float> BinaryVectorFloat32Serializer
        = new(BinaryVectorDataType.Float32);

    private static readonly BinaryVectorSerializer<BinaryVectorInt8, sbyte> BinaryVectorInt8Serializer
        = new(BinaryVectorDataType.Int8);

    private static readonly BinaryVectorSerializer<BinaryVectorPackedBit, byte> BinaryVectorPackedBitSerializer
        = new(BinaryVectorDataType.PackedBit);

    private readonly ConcurrentDictionary<IReadOnlyEntityType, IBsonSerializer> _entitySerializersCache = new();

    private readonly ConcurrentDictionary<(IReadOnlyProperty? Property, IReadOnlyProperty? NamedProperty), IBsonSerializer>
        _dateTimeSerializersCache = new();

    private readonly Func<bool> _allowNonUtcDateTimes;

    /// <summary>
    /// Creates a <see cref="BsonSerializerFactory"/> that only accepts <see cref="DateTimeKind.Utc"/> <see cref="DateTime"/> values.
    /// </summary>
    public BsonSerializerFactory()
        : this(() => false)
    {
    }

    internal BsonSerializerFactory(Func<bool> allowNonUtcDateTimes)
    {
        _allowNonUtcDateTimes = allowNonUtcDateTimes;
    }

    /// <summary>
    /// A factory that never wraps a <see cref="DateTime"/> serializer, so it returns the driver's serializers unchanged. Used
    /// for reading (which is never validated), for the field serializers handed to driver LINQ (which requires both operands
    /// of a comparison to have equal serializers, so query constants and parameters are validated by the translation
    /// instead), for discriminator values, and for the bounds of a Queryable Encryption range index in the generated schema,
    /// which are therefore not validated.
    /// </summary>
    internal static readonly BsonSerializerFactory NonValidating = new(() => true);

    /// <summary>
    /// <see langword="true"/> if non-Utc <see cref="DateTime"/> values are accepted (the <c>AllowNonUtcDateTimes()</c> option).
    /// </summary>
    internal bool AllowNonUtcDateTimes => _allowNonUtcDateTimes();

    internal IBsonSerializer GetEntitySerializer(IReadOnlyEntityType entityType) =>
        _entitySerializersCache.GetOrAdd(entityType, CreateEntitySerializer);

    internal IBsonSerializer CreateEntitySerializer(IReadOnlyEntityType entityType) =>
        CreateGenericSerializer(typeof(EntitySerializer<>), [entityType.ClrType], entityType, this);

    // namedProperty only feeds error messages (a value converter's provider type, and the elements of an array or collection,
    // are serialized without the property, so that the property's DateTimeKind configuration keeps being ignored there, as it
    // always was; the message still names the property).
    internal IBsonSerializer CreateTypeSerializer(
        Type type, IReadOnlyProperty? property = null, IReadOnlyProperty? namedProperty = null)
        => type switch
        {
            _ when type == typeof(bool) => BooleanSerializer.Instance,
            _ when type == typeof(byte) => ByteSerializer.Instance,
            _ when type == typeof(char) => new CharSerializer(),
            _ when type == typeof(DateTime) => GetDateTimeSerializer(property, namedProperty),
            _ when type == typeof(DateTimeOffset) => new DateTimeOffsetSerializer(),
            _ when type == typeof(DateOnly) => DateOnlySerializer.Instance,
            _ when type == typeof(TimeOnly) => TimeOnlySerializer.Instance,
            _ when type == typeof(decimal) => new DecimalSerializer(),
            _ when type == typeof(double) => DoubleSerializer.Instance,
            _ when type == typeof(Guid) => GuidSerializer.StandardInstance,
            _ when type == typeof(short) => Int16Serializer.Instance,
            _ when type == typeof(int) => Int32Serializer.Instance,
            _ when type == typeof(long) => Int64Serializer.Instance,
            _ when type == typeof(ObjectId) => ObjectIdSerializer.Instance,
            _ when type == typeof(TimeSpan) => new TimeSpanSerializer(),
            _ when type == typeof(sbyte) => SByteSerializer.Instance,
            _ when type == typeof(float) => SingleSerializer.Instance,
            _ when type == typeof(string) => StringSerializer.Instance,
            _ when type == typeof(ushort) => UInt16Serializer.Instance,
            _ when type == typeof(uint) => new UInt32Serializer(),
            _ when type == typeof(ulong) => UInt64Serializer.Instance,
            _ when type == typeof(Decimal128) => Decimal128Serializer.Instance,
            _ when type == typeof(byte[]) => ByteArraySerializer.Instance,
            _ when type == typeof(BinaryVectorFloat32) => BinaryVectorFloat32Serializer,
            _ when type == typeof(BinaryVectorInt8) => BinaryVectorInt8Serializer,
            _ when type == typeof(BinaryVectorPackedBit) => BinaryVectorPackedBitSerializer,
            _ when type.IsEnum => EnumSerializer.Create(type),
            {IsArray: true}
                => GetArraySerializer(type, CreateTypeSerializer(type.GetElementType()!, namedProperty: property ?? namedProperty)),
            {IsGenericType: true} when type.GetGenericTypeDefinition() == typeof(Nullable<>)
                => GetNullableSerializer(type.GetGenericArguments()[0], property, namedProperty),
            {IsGenericType: true} when SupportsDictionary(type)
                => GetDictionarySerializer(type),
            {IsGenericType: true}
                => GetCollectionSerializer(
                    type, CreateTypeSerializer(type.GetGenericArguments()[0], namedProperty: property ?? namedProperty)),
            {IsValueType: true, IsPrimitive: false}
                // Adapted from BsonClassMapSerializationProvider in the C# driver
                => (IBsonSerializer)Activator.CreateInstance(
                    typeof(BsonClassMapSerializer<>).MakeGenericType(type), BsonClassMap.LookupClassMap(type))!,
            _ => throw new NotSupportedException($"No known serializer for type '{type.ShortDisplayName()}'.")
        };

    internal static BsonType GetBsonType(Type type)
        => type switch
        {
            _ when type == typeof(bool) => BsonType.Boolean,
            _ when type == typeof(byte) => BsonType.Int32,
            _ when type == typeof(char) => BsonType.Int32,
            _ when type == typeof(DateTime) => BsonType.DateTime,
            _ when type == typeof(DateTimeOffset) => BsonType.Document,
            _ when type == typeof(DateOnly) => BsonType.DateTime,
            _ when type == typeof(TimeOnly) => BsonType.Int64,
            _ when type == typeof(decimal) => BsonType.Decimal128,
            _ when type == typeof(double) => BsonType.Double,
            _ when type == typeof(Guid) => BsonType.Binary,
            _ when type == typeof(short) => BsonType.Int32,
            _ when type == typeof(int) => BsonType.Int32,
            _ when type == typeof(long) => BsonType.Int64,
            _ when type == typeof(ObjectId) => BsonType.ObjectId,
            _ when type == typeof(TimeSpan) => BsonType.String,
            _ when type == typeof(sbyte) => BsonType.Int32,
            _ when type == typeof(float) => BsonType.Double,
            _ when type == typeof(string) => BsonType.String,
            _ when type == typeof(ushort) => BsonType.Int32,
            _ when type == typeof(uint) => BsonType.Int32,
            _ when type == typeof(ulong) => BsonType.Int64,
            _ when type == typeof(Decimal128) => BsonType.Decimal128,
            _ when type == typeof(byte[]) => BsonType.Binary,
            _ when type.IsEnum => Enum.GetUnderlyingType(type) == typeof(long) ? BsonType.Int64 : BsonType.Int32,
            {IsArray: true} => BsonType.Array,
            {IsGenericType: true} when type.GetGenericTypeDefinition() == typeof(Nullable<>)
                => GetBsonType(type.GetGenericArguments()[0]),
            {IsGenericType: true} when SupportsDictionary(type) => BsonType.Document,
            {IsGenericType: true} => BsonType.Array,
            _ => BsonType.Document
        };

    internal IBsonSerializer CreateTypeSerializer(IReadOnlyProperty property)
    {
        if (property.FindTypeMapping() is {Converter: { } converter})
        {
            return CreateValueConverterSerializer(converter, property);
        }

        var serializer = CreateTypeSerializer(property.ClrType, property);

        return property.GetBsonRepresentation() is { } bsonRepresentation
            ? ApplyBsonRepresentation(bsonRepresentation, serializer)
            : serializer;
    }

    private IBsonSerializer CreateValueConverterSerializer(ValueConverter converter, IReadOnlyProperty property)
    {
        if (converter.ModelClrType.IsNullableValueType())
        {
            throw new NotSupportedException(
                $"Unsupported ValueConverter for 'Nullable<{converter.ModelClrType.UnwrapNullableType().Name
                }>' encountered. Null conversion must be left to EF Core. "
                + $"If using HasConversion with conversion expressions directly move them to constructor arguments of a ValueConverter instead. "
                + $"For example: mb.Entity<{property.DeclaringType.DisplayName()}>().Property(e => e.{property.Name
                }).HasConversion(x => x, y => y) becomes .HasConversion(new ValueConverter(x => x, y => y));");
        }

        var typeSerializer = CreateTypeSerializer(converter.ProviderClrType, namedProperty: property);

        if (property.GetBsonRepresentation() is { } bsonRepresentation)
        {
            typeSerializer = ApplyBsonRepresentation(bsonRepresentation, typeSerializer);
        }

        var valueConverterSerializerType = typeof(ValueConverterSerializer<,>)
            .MakeGenericType(converter.ModelClrType, converter.ProviderClrType);

        return (IBsonSerializer?)Activator.CreateInstance(valueConverterSerializerType, converter, typeSerializer)
               ?? throw new InvalidOperationException($"Unable to create '{valueConverterSerializerType.ShortDisplayName()}'.");
    }

    private static IBsonSerializer ApplyBsonRepresentation(
        BsonRepresentationConfiguration representation,
        IBsonSerializer typeSerializer)
    {
        if (typeSerializer is INullableSerializer nullableSerializer)
        {
            var valueSerializer = ApplyBsonRepresentation(representation, nullableSerializer.ValueSerializer);
            return NullableSerializer.Create(valueSerializer);
        }

        if (typeSerializer is not IRepresentationConfigurable representationConfigurable)
        {
            return typeSerializer;
        }

        var representationTypeSerializer = representationConfigurable.WithRepresentation(representation.BsonType);
        if (representationTypeSerializer is not IRepresentationConverterConfigurable converterConfigurable)
        {
            return representationTypeSerializer;
        }

        var allowOverflow = representation.AllowOverflow ?? false;
        var allowTruncation = representation.AllowTruncation ?? representation.BsonType == BsonType.Decimal128;
        return converterConfigurable.WithConverter(new RepresentationConverter(allowOverflow, allowTruncation));
    }

    private static DateTimeSerializer GetDriverDateTimeSerializer(IReadOnlyProperty? property)
        => property?.GetDateTimeKind() switch
        {
            DateTimeKind.Local => DateTimeSerializer.LocalInstance,
            DateTimeKind.Utc => DateTimeSerializer.UtcInstance,
            _ => DateTimeSerializer.Instance
        };

    private IBsonSerializer GetDateTimeSerializer(IReadOnlyProperty? property, IReadOnlyProperty? namedProperty)
    {
        var driverSerializer = GetDriverDateTimeSerializer(property);
        if (_allowNonUtcDateTimes())
        {
            return driverSerializer;
        }

        // The update pipeline asks for a serializer per property of every entity it writes, so the serializer is cached and
        // the name for the error message is only formatted when a value is rejected.
        return _dateTimeSerializersCache.GetOrAdd(
            (property, namedProperty),
            static (key, driver) => new UtcDateTimeSerializer(
                driver, allowLocal: key.Property?.GetDateTimeKind() == DateTimeKind.Local, key.Property ?? key.NamedProperty),
            driverSerializer);
    }

    private IBsonSerializer GetNullableSerializer(Type elementType, IReadOnlyProperty? property, IReadOnlyProperty? namedProperty)
        => CreateGenericSerializer(
            typeof(NullableSerializer<>), [elementType], CreateTypeSerializer(elementType, property, namedProperty));

    private static IBsonSerializer GetArraySerializer(Type type, IBsonSerializer childSerializer)
    {
        if (type.GetArrayRank() != 1)
        {
            throw new NotSupportedException($"Unsupported multi-dimensional array type '{type.ShortDisplayName()
            }'. Only single-dimension arrays are supported.");
        }

        return CreateGenericSerializer(typeof(ArraySerializer<>), [type.GetElementType()!], childSerializer);
    }

    internal IBsonSerializer GetNavigationSerializer(IReadOnlyNavigation navigation)
        => navigation.IsCollection
            ? GetCollectionSerializer(navigation.ClrType, GetEntitySerializer(navigation.TargetEntityType))
            : GetEntitySerializer(navigation.TargetEntityType);

    private static IBsonSerializer GetCollectionSerializer(Type type, IBsonSerializer childSerializer)
    {
        var memoryType = type.TryGetItemType(typeof(Memory<>));
        if (memoryType is not null)
        {
            return CreateGenericSerializer(typeof(MemorySerializer<>), [memoryType]);
        }

        var readOnlyMemoryType = type.TryGetItemType(typeof(ReadOnlyMemory<>));
        if (readOnlyMemoryType is not null)
        {
            return CreateGenericSerializer(typeof(ReadonlyMemorySerializer<>), [readOnlyMemoryType]);
        }

        var enumerableInterface = type.GetGenericTypeDefinition() == typeof(IEnumerable<>)
            ? type
            : type.GetInterfaces().FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>));

        if (enumerableInterface == null)
        {
            throw new NotSupportedException($"Unsupported collection type '{type.ShortDisplayName()}'.");
        }

        var itemType = enumerableInterface.GetTypeInfo().GetGenericArguments()[0];

        var readOnlyCollectionType = typeof(ReadOnlyCollection<>).MakeGenericType(itemType);
        if (type == readOnlyCollectionType)
        {
            return CreateGenericSerializer(typeof(ReadOnlyCollectionSerializer<>), [itemType], childSerializer);
        }

        if (readOnlyCollectionType.GetTypeInfo().IsAssignableFrom(type))
        {
            return CreateGenericSerializer(typeof(ReadOnlyCollectionSubclassSerializer<,>), [type, itemType], childSerializer);
        }

        if (type.IsInterface)
        {
            var listType = typeof(List<>).MakeGenericType(itemType);
            if (type.IsAssignableFrom(listType))
            {
                return CreateGenericSerializer(typeof(IEnumerableDeserializingAsCollectionSerializer<,,>),
                    [type, itemType, listType], childSerializer);
            }
        }

        return CreateGenericSerializer(typeof(EnumerableInterfaceImplementerSerializer<,>), [type, itemType], childSerializer);
    }

    internal BsonSerializationInfo GetPropertySerializationInfo(IReadOnlyProperty property)
    {
        var serializer = CreateTypeSerializer(property);

        if (property.IsPrimaryKey() && property.DeclaringType is IEntityType entityType
                                    && entityType.FindPrimaryKey()?.Properties.Count > 1)
        {
            return BsonSerializationInfo.CreateWithPath(
                ["_id", property.GetElementName()], serializer, serializer.ValueType);
        }

        var type = property.ClrType;
        var binaryVectorType = property.GetBinaryVectorDataType();
        if (binaryVectorType != null)
        {
            return new BsonSerializationInfo(
                property.GetElementName(),
                CreateBinaryVectorSerializer(type, binaryVectorType.Value),
                serializer.ValueType);
        }

        return new BsonSerializationInfo(property.GetElementName(), serializer, serializer.ValueType);
    }

    private static IBsonSerializer CreateBinaryVectorSerializer(Type type, BinaryVectorDataType binaryVectorDataType)
    {
        if (type.IsArray)
        {
            return CreateSerializerInstance(typeof(ArrayAsBinaryVectorSerializer<>).MakeGenericType(type.GetElementType()!), binaryVectorDataType);
        }

        var memoryType = type.TryGetItemType(typeof(Memory<>));
        if (memoryType is not null)
        {
            return CreateSerializerInstance(typeof(MemoryAsBinaryVectorSerializer<>).MakeGenericType(memoryType), binaryVectorDataType);
        }

        var readOnlyMemoryType = type.TryGetItemType(typeof(ReadOnlyMemory<>));
        if (readOnlyMemoryType is not null)
        {
            return CreateSerializerInstance(typeof(ReadOnlyMemoryAsBinaryVectorSerializer<>).MakeGenericType(readOnlyMemoryType), binaryVectorDataType);
        }

        throw new NotSupportedException($"Type '{type.ShortDisplayName()}' cannot be serialized as a binary vector.");

        static IBsonSerializer CreateSerializerInstance(Type serializerType, BinaryVectorDataType binaryVectorDataType)
            => (IBsonSerializer)Activator.CreateInstance(serializerType, binaryVectorDataType)!;
    }

    private static IBsonSerializer GetDictionarySerializer(Type type)
    {
        var genericTypeDefinition = type.GetGenericTypeDefinition();

        var dictionaryInterface = genericTypeDefinition == typeof(IDictionary<,>)
            ? type
            : type.GetInterfaces().FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IDictionary<,>));

        if (dictionaryInterface != null)
        {
            var genericArguments = dictionaryInterface.GetTypeInfo().GetGenericArguments();
            var keyType = genericArguments[0];
            var valueType = genericArguments[1];
            var concreteType = type.IsInterface
                ? typeof(Dictionary<,>).MakeGenericType(keyType, valueType)
                : type;
            return CreateGenericSerializer(typeof(DictionaryInterfaceImplementerSerializer<,,>),
                [concreteType, keyType, valueType]);
        }

        var readOnlyDictionaryInterface = genericTypeDefinition == typeof(IReadOnlyDictionary<,>)
            ? type
            : type.GetInterfaces()
                .FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IReadOnlyDictionary<,>));

        if (readOnlyDictionaryInterface != null)
        {
            var genericArguments = readOnlyDictionaryInterface.GetTypeInfo().GetGenericArguments();
            var keyType = genericArguments[0];
            var valueType = genericArguments[1];
            var concreteType = type.IsInterface
                ? typeof(ReadOnlyDictionary<,>).MakeGenericType(keyType, valueType)
                : type;
            return CreateGenericSerializer(typeof(ReadOnlyDictionaryInterfaceImplementerSerializer<,,>),
                [concreteType, keyType, valueType]);
        }

        throw new NotSupportedException($"Unsupported dictionary type '{type.ShortDisplayName()}'.");
    }

    private static IBsonSerializer CreateGenericSerializer(Type serializer, Type[] genericArgs, params object[] constructorArgs)
        => (IBsonSerializer)Activator.CreateInstance(serializer.MakeGenericType(genericArgs), constructorArgs)!;
}
