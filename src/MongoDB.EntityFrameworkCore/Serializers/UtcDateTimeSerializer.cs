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
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Serializers;

namespace MongoDB.EntityFrameworkCore.Serializers;

/// <summary>
/// Wraps the driver's <see cref="DateTimeSerializer"/> so that only <see cref="DateTimeKind.Utc"/> values are written.
/// </summary>
/// <remarks>
/// A BSON date is an absolute UTC instant, but the driver converts a <see cref="DateTimeKind.Unspecified"/> or
/// <see cref="DateTimeKind.Local"/> value with the host machine's time zone, so what is stored would depend on where the
/// application runs. Reading is unchanged. This serializer is used where the provider writes values itself (SaveChanges and
/// constant <c>ExecuteUpdate</c> setters). Queries use the driver's own serializers for fields, because driver LINQ requires
/// both operands of a comparison to have equal serializers and uses its own for computed values such as <c>AddDays</c>;
/// query constants and parameters are checked with <see cref="Validate"/> by
/// <c>MongoEFToLinqTranslatingExpressionVisitor</c> instead.
/// </remarks>
internal sealed class UtcDateTimeSerializer
    : StructSerializerBase<DateTime>, IRepresentationConfigurable<UtcDateTimeSerializer>
{
    private readonly DateTimeSerializer _inner;
    private readonly bool _allowLocal;
    private readonly string? _propertyName;
    private readonly IReadOnlyPropertyBase? _property;

    /// <param name="inner">The driver serializer that does the reading and writing.</param>
    /// <param name="allowLocal">
    /// <see langword="true"/> for a property that was configured for local time (<c>HasDateTimeKind(DateTimeKind.Local)</c>),
    /// which keeps accepting <see cref="DateTimeKind.Local"/> values.
    /// </param>
    /// <param name="propertyName">The property being serialized, for the error message, or <see langword="null"/>.</param>
    public UtcDateTimeSerializer(DateTimeSerializer inner, bool allowLocal, string? propertyName)
    {
        ArgumentNullException.ThrowIfNull(inner);

        _inner = inner;
        _allowLocal = allowLocal;
        _propertyName = propertyName;
    }

    /// <param name="inner">The driver serializer that does the reading and writing.</param>
    /// <param name="allowLocal">
    /// <see langword="true"/> for a property that was configured for local time (<c>HasDateTimeKind(DateTimeKind.Local)</c>),
    /// which keeps accepting <see cref="DateTimeKind.Local"/> values.
    /// </param>
    /// <param name="property">
    /// The property being serialized, or <see langword="null"/>. Its name is only formatted if a value is rejected, because
    /// the update pipeline asks for a serializer for every property of every entity it writes.
    /// </param>
    public UtcDateTimeSerializer(DateTimeSerializer inner, bool allowLocal, IReadOnlyPropertyBase? property)
        : this(inner, allowLocal, propertyName: null, property)
    {
    }

    private UtcDateTimeSerializer(
        DateTimeSerializer inner, bool allowLocal, string? propertyName, IReadOnlyPropertyBase? property)
        : this(inner, allowLocal, propertyName)
    {
        _property = property;
    }

    /// <inheritdoc />
    public BsonType Representation => _inner.Representation;

    /// <inheritdoc />
    public override DateTime Deserialize(BsonDeserializationContext context, BsonDeserializationArgs args)
        => _inner.Deserialize(context, args);

    /// <inheritdoc />
    public override void Serialize(BsonSerializationContext context, BsonSerializationArgs args, DateTime value)
    {
        if (!IsAccepted(value, _allowLocal))
        {
            Throw(value, _allowLocal, _propertyName ?? (_property == null ? null : GetPropertyName(_property)));
        }

        _inner.Serialize(context, args, value);
    }

    /// <inheritdoc />
    public UtcDateTimeSerializer WithRepresentation(BsonType representation)
        => new(_inner.WithRepresentation(representation), _allowLocal, _propertyName, _property);

    IBsonSerializer IRepresentationConfigurable.WithRepresentation(BsonType representation)
        => WithRepresentation(representation);

    /// <summary>
    /// The one implementation of the rule, shared by this serializer (writes) and the query translation (query constants and
    /// parameters, which the driver serializes with serializers of its own choosing).
    /// </summary>
    /// <param name="value">The value about to be converted to BSON.</param>
    /// <param name="allowLocal"><see langword="true"/> to also accept <see cref="DateTimeKind.Local"/>.</param>
    /// <param name="propertyName">The property the value is for, for the error message, or <see langword="null"/>.</param>
    /// <exception cref="InvalidOperationException">The value's kind is not accepted.</exception>
    internal static void Validate(DateTime value, bool allowLocal, string? propertyName)
    {
        if (!IsAccepted(value, allowLocal))
        {
            Throw(value, allowLocal, propertyName);
        }
    }

    private static bool IsAccepted(DateTime value, bool allowLocal)
        => value.Kind == DateTimeKind.Utc
           || (value.Kind == DateTimeKind.Local && allowLocal)
           || value == DateTime.MinValue
           || value == DateTime.MaxValue;

    private static void Throw(DateTime value, bool allowLocal, string? propertyName)
    {
        var target = propertyName == null ? "" : $" for property '{propertyName}'";
        var supported = allowLocal ? "DateTimeKind.Utc or DateTimeKind.Local" : "DateTimeKind.Utc";
        throw new InvalidOperationException(
            $"Cannot write DateTime{target} with Kind={value.Kind}; only {supported} is supported, because a BSON date is a UTC "
            + "instant and converting from an unspecified or local kind depends on the time zone of the machine running the "
            + "application. Use DateTime.UtcNow, DateTime.SpecifyKind(value, DateTimeKind.Utc) or value.ToUniversalTime(). "
            + "To keep converting through the host's time zone, call AllowNonUtcDateTimes() in the UseMongoDB options.");
    }

    /// <summary>
    /// The name a property is given in the error message.
    /// </summary>
    /// <param name="property">The property.</param>
    /// <returns>The declaring type's display name and the property name.</returns>
    internal static string GetPropertyName(IReadOnlyPropertyBase property)
        => $"{property.DeclaringType.DisplayName()}.{property.Name}";

    /// <inheritdoc />
    /// <remarks>
    /// The property name only feeds the error message, so it is not part of equality: the driver requires both operands of
    /// a comparison to have equal serializers, and two properties' serializers must compare equal when they convert alike.
    /// </remarks>
    public override bool Equals(object? obj)
        => obj is UtcDateTimeSerializer other
           && _allowLocal == other._allowLocal
           && _inner.Equals(other._inner);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(_inner, _allowLocal);
}
