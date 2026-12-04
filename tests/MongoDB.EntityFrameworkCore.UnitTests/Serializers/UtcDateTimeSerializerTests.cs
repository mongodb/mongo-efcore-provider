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

using MongoDB.Bson;
using MongoDB.Bson.IO;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Serializers;
using MongoDB.EntityFrameworkCore.Serializers;

namespace MongoDB.EntityFrameworkCore.UnitTests.Serializers;

public class UtcDateTimeSerializerTests
{
    private static BsonValue Write(UtcDateTimeSerializer serializer, DateTime value)
    {
        var document = new BsonDocument();
        using (var writer = new BsonDocumentWriter(document))
        {
            writer.WriteStartDocument();
            writer.WriteName("v");
            serializer.Serialize(BsonSerializationContext.CreateRoot(writer), value);
            writer.WriteEndDocument();
        }

        return document["v"];
    }

    private static UtcDateTimeSerializer Strict(string? property = null)
        => new(DateTimeSerializer.Instance, allowLocal: false, property);

    private static UtcDateTimeSerializer AllowingLocal(string? property = null)
        => new(DateTimeSerializer.LocalInstance, allowLocal: true, property);

    [Fact]
    public void Utc_value_is_written_unchanged()
    {
        var value = new DateTime(2008, 10, 24, 1, 2, 3, DateTimeKind.Utc);

        var written = Write(Strict(), value);

        Assert.Equal(BsonType.DateTime, written.BsonType);
        Assert.Equal(value, written.ToUniversalTime());
    }

    [Theory]
    [InlineData(DateTimeKind.Unspecified)]
    [InlineData(DateTimeKind.Local)]
    public void Non_utc_value_throws_naming_the_property_the_kind_and_the_opt_out(DateTimeKind kind)
    {
        var value = DateTime.SpecifyKind(new DateTime(2008, 10, 24), kind);

        var exception = Assert.Throws<InvalidOperationException>(() => Write(Strict("Order.OrderDate"), value));

        Assert.Contains("Order.OrderDate", exception.Message);
        Assert.Contains($"Kind={kind}", exception.Message);
        Assert.Contains("AllowNonUtcDateTimes", exception.Message);
    }

    [Fact]
    public void Message_without_a_property_omits_the_property_clause()
    {
        var exception = Assert.Throws<InvalidOperationException>(
            () => Write(Strict(), DateTime.SpecifyKind(new DateTime(2008, 10, 24), DateTimeKind.Unspecified)));

        Assert.DoesNotContain("property", exception.Message);
    }

    [Fact]
    public void Local_is_accepted_when_allowed_but_unspecified_is_not()
    {
        var local = DateTime.SpecifyKind(new DateTime(2008, 10, 24, 12, 0, 0), DateTimeKind.Local);
        Assert.Equal(local.ToUniversalTime(), Write(AllowingLocal("P"), local).ToUniversalTime());

        var unspecified = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        var exception = Assert.Throws<InvalidOperationException>(() => Write(AllowingLocal("P"), unspecified));
        Assert.Contains("Kind=Unspecified", exception.Message);
    }

    [Theory]
    [InlineData(DateTimeKind.Unspecified)]
    [InlineData(DateTimeKind.Local)]
    [InlineData(DateTimeKind.Utc)]
    public void MinValue_and_MaxValue_are_accepted_whatever_the_kind(DateTimeKind kind)
    {
        Write(Strict(), DateTime.SpecifyKind(DateTime.MinValue, kind));
        Write(Strict(), DateTime.SpecifyKind(DateTime.MaxValue, kind));
    }

    [Fact]
    public void Deserialize_delegates_to_the_inner_serializer()
    {
        var document = new BsonDocument("v", new BsonDateTime(new DateTime(2008, 10, 24, 1, 2, 3, DateTimeKind.Utc)));
        using var reader = new BsonDocumentReader(document);
        reader.ReadStartDocument();
        reader.ReadName("v");

        var value = Strict().Deserialize(BsonDeserializationContext.CreateRoot(reader));

        Assert.Equal(new DateTime(2008, 10, 24, 1, 2, 3, DateTimeKind.Utc), value);
        Assert.Equal(DateTimeKind.Utc, value.Kind);
    }

    [Fact]
    public void WithRepresentation_keeps_the_check_and_changes_the_representation()
    {
        var configured = (UtcDateTimeSerializer)((IRepresentationConfigurable)Strict("P")).WithRepresentation(BsonType.String);

        Assert.Equal(BsonType.String, configured.Representation);
        Assert.Equal(BsonType.String, Write(configured, new DateTime(2008, 10, 24, 0, 0, 0, DateTimeKind.Utc)).BsonType);
        Assert.Throws<InvalidOperationException>(
            () => Write(configured, DateTime.SpecifyKind(new DateTime(2008, 10, 24), DateTimeKind.Unspecified)));
    }

    [Fact]
    public void Serializers_with_the_same_configuration_are_equal()
    {
        Assert.Equal(Strict("P"), Strict("P"));
        Assert.NotEqual(Strict("P"), AllowingLocal("P"));
        Assert.Equal(Strict("P").GetHashCode(), Strict("P").GetHashCode());
    }
}
