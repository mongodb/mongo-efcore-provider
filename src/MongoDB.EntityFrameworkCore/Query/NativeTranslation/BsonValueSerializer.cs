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
using System.Globalization;
using MongoDB.Bson;
using MongoDB.Bson.IO;
using MongoDB.Bson.Serialization;

namespace MongoDB.EntityFrameworkCore.Query.NativeTranslation;

/// <summary>
/// Value serialization shared by the renderer (<see cref="MongoQueryLanguageRenderer"/>, constants) and the
/// parameter binder (<see cref="MongoPipelineFactory"/>), so a constant and a parameter serialize identically.
/// </summary>
internal static class BsonValueSerializer
{
    /// <summary>
    /// Field name wrapping a bare scalar in a <see cref="BsonDocument"/>, including scalar-aggregate output stages;
    /// read back in <see cref="Visitors.MongoShapedQueryCompilingExpressionVisitor"/>.
    /// </summary>
    internal const string ScalarField = "v";

    /// <summary>
    /// Coerces a CLR value to <paramref name="target"/> (unwrapping <c>Nullable&lt;T&gt;</c>; enum and numeric
    /// promotion), because serializers cast hard to their exact type. Throws <see cref="InvalidCastException"/> when
    /// a numeric conversion would change the value.
    /// </summary>
    public static object? Coerce(Type target, object? value)
    {
        if (value is null)
            return null;

        var resolved = Nullable.GetUnderlyingType(target) ?? target;
        var valueType = value.GetType();
        if (valueType == resolved)
            return value;

        if (resolved.IsEnum && Enum.GetUnderlyingType(resolved) is var enumBase &&
            (valueType == enumBase || value is IConvertible))
            return Enum.ToObject(resolved, value);

        if (value is IConvertible && (resolved.IsPrimitive || resolved == typeof(decimal)))
        {
            var converted = Convert.ChangeType(value, resolved, CultureInfo.InvariantCulture);
            if (!RoundTrips(converted, value))
            {
                // Convert.ChangeType rounds (2.5 -> 2), which would match rows the original value never equals.
                throw new InvalidCastException(
                    $"Value '{value}' of type '{valueType.Name}' cannot be converted to '{resolved.Name}' without loss.");
            }

            return converted;
        }

        return value;
    }

    private static bool RoundTrips(object converted, object original)
    {
        try
        {
            return Equals(Convert.ChangeType(converted, original.GetType(), CultureInfo.InvariantCulture), original);
        }
        catch (Exception ex) when (ex is InvalidCastException or FormatException or OverflowException)
        {
            return false;
        }
    }

    /// <summary>
    /// Serializes <paramref name="value"/> through <paramref name="serializer"/> inside a <c>"v"</c> wrapper and
    /// returns the wrapped value. Callers must <see cref="Coerce"/> first.
    /// </summary>
    public static BsonValue SerializeThroughWriter(IBsonSerializer serializer, object? value)
    {
        var doc = new BsonDocument();
        using (var writer = new BsonDocumentWriter(doc))
        {
            writer.WriteStartDocument();
            writer.WriteName(ScalarField);
            serializer.Serialize(BsonSerializationContext.CreateRoot(writer), value);
            writer.WriteEndDocument();
        }

        return doc[ScalarField];
    }

    /// <summary>
    /// <see cref="SerializeThroughWriter"/>, except a null value for a serializer of a non-nullable value type
    /// (<c>int</c>, enum, <c>Guid</c>, ...) becomes <see cref="BsonNull"/> instead of a <see cref="NullReferenceException"/>
    /// (a null parameter or list element compared with a non-nullable property); matches driver-LINQ, where
    /// <c>{field: null}</c> matches a missing/null field. Callers must <see cref="Coerce"/> first.
    /// </summary>
    public static BsonValue SerializeNullAware(IBsonSerializer serializer, object? value)
        => value is null && serializer.ValueType.IsValueType && Nullable.GetUnderlyingType(serializer.ValueType) is null
            ? BsonNull.Value
            : SerializeThroughWriter(serializer, value);
}
