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
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;
using static MongoDB.EntityFrameworkCore.FunctionalTests.Serialization.NonUtcDateTimeTestHelpers;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Serialization;

public class NonUtcDateTimeQueryTests(TemporaryDatabaseFixture database) : BaseSerializationTests(database)
{
    private class Order : BaseIdEntity
    {
        public DateTime OrderDate { get; set; }
        public DateTime? ShippedDate { get; set; }
        public List<DateTime> Reminders { get; set; } = [];
        public DateTime[] Milestones { get; set; } = [];
        public List<DateTime?> Snoozes { get; set; } = [];
        public Shipment? Shipment { get; set; }
        public List<Line> Lines { get; set; } = [];
    }

    private class Shipment
    {
        public DateTime Dispatched { get; set; }
    }

    private class Line
    {
        public DateTime Packed { get; set; }
    }

    private static void ConfigureOrder(ModelBuilder modelBuilder)
        => modelBuilder.Entity<Order>(b =>
        {
            b.OwnsOne(o => o.Shipment);
            b.OwnsMany(o => o.Lines);
        });

    // variant makes the collection name unique per theory row: on MongoDB 5.0 and 6.0, creating a collection that already
    // exists fails.
    private IMongoCollection<Order> SeedOrder(object? variant = null, [CallerMemberName] string? name = null)
    {
        var collection = Database.CreateCollection<Order>(name, variant);
        using var seed = SingleEntityDbContext.Create(collection, ConfigureOrder);
        seed.Entities.Add(new Order {OrderDate = Utc, ShippedDate = Utc});
        seed.SaveChanges();
        return collection;
    }

    [Fact]
    public void Where_constant_non_utc_throws()
    {
        var collection = SeedOrder();
        using var db = SingleEntityDbContext.Create(collection, ConfigureOrder);

        AssertRejected(
            () => db.Entities.Where(o => o.OrderDate == new DateTime(2008, 10, 24, 12, 0, 0, DateTimeKind.Unspecified)).ToList(),
            "Order.OrderDate");
    }

    [Fact]
    public void Where_constant_utc_matches()
    {
        var collection = SeedOrder();
        using var db = SingleEntityDbContext.Create(collection, ConfigureOrder);

        var result = db.Entities.Where(o => o.OrderDate == new DateTime(2008, 10, 24, 12, 0, 0, DateTimeKind.Utc)).ToList();

        Assert.Single(result);
    }

    [Theory]
    [InlineData(DateTimeKind.Unspecified)]
    [InlineData(DateTimeKind.Local)]
    public void Where_parameter_non_utc_throws(DateTimeKind kind)
    {
        var collection = SeedOrder(kind);
        using var db = SingleEntityDbContext.Create(collection, ConfigureOrder);
        var when = DateTime.SpecifyKind(Utc, kind);

        AssertRejected(() => db.Entities.Where(o => o.OrderDate > when).ToList(), "Order.OrderDate");
    }

    [Fact]
    public void Where_nullable_parameter_non_utc_throws()
    {
        var collection = SeedOrder();
        using var db = SingleEntityDbContext.Create(collection, ConfigureOrder);
        DateTime? when = Unspecified;

        AssertRejected(() => db.Entities.Where(o => o.ShippedDate == when).ToList(), "Order.ShippedDate");
    }

    [Fact]
    public void Where_Contains_list_of_non_utc_throws()
    {
        var collection = SeedOrder();
        using var db = SingleEntityDbContext.Create(collection, ConfigureOrder);
        var dates = new List<DateTime> {Utc, Unspecified};

        AssertRejected(() => db.Entities.Where(o => dates.Contains(o.OrderDate)).ToList());
    }

    [Fact]
    public async Task Where_async_non_utc_throws()
    {
        var collection = SeedOrder();
        using var db = SingleEntityDbContext.Create(collection, ConfigureOrder);
        var when = Unspecified;

        await AssertRejectedAsync(() => db.Entities.Where(o => o.OrderDate > when).ToListAsync());
    }

#if !EF8
    [Fact]
    public void ExecuteUpdate_setter_non_utc_throws_and_utc_works()
    {
        var collection = SeedOrder();
        // EF9's ExecuteUpdate cannot translate an entity with owned navigations, and the setters under test only touch scalars.
        using var db = SingleEntityDbContext.Create(
            collection, mb => mb.Entity<Order>(b =>
            {
                b.Ignore(o => o.Shipment);
                b.Ignore(o => o.Lines);
            }));

        AssertRejected(() => db.Entities.ExecuteUpdate(s => s.SetProperty(o => o.OrderDate, Unspecified)));
        Assert.Equal(Utc, collection.Find(FilterDefinition<Order>.Empty).Single().OrderDate);

        var other = Utc.AddDays(3);
        db.Entities.ExecuteUpdate(s => s.SetProperty(o => o.OrderDate, other));
        Assert.Equal(other, collection.Find(FilterDefinition<Order>.Empty).Single().OrderDate);

        // A self-referencing setter computes from the stored (Utc) value and must keep working.
        db.Entities.ExecuteUpdate(s => s.SetProperty(o => o.OrderDate, o => o.OrderDate.AddDays(1)));
        Assert.Equal(other.AddDays(1), collection.Find(FilterDefinition<Order>.Empty).Single().OrderDate);
    }

    [Fact]
    public void ExecuteUpdate_self_referencing_setter_with_a_non_utc_value_throws()
    {
        var collection = SeedOrder();
        using var db = SingleEntityDbContext.Create(
            collection, mb => mb.Entity<Order>(b =>
            {
                b.Ignore(o => o.Shipment);
                b.Ignore(o => o.Lines);
            }));

        // When the check was made by the field serializer, the driver threw while rendering the aggregation expression and the
        // outer exception was EF Core's "could not be translated", with ours buried as an inner exception (AssertRejected walks
        // the InnerException chain). The value is now checked while the setter body is translated, so ours is the outer one.
        AssertRejected(
            () => db.Entities.ExecuteUpdate(s => s.SetProperty(o => o.OrderDate, o => o.ShippedDate ?? Unspecified)),
            "Kind=Unspecified");
        var exception = Record.Exception(
            () => db.Entities.ExecuteUpdate(s => s.SetProperty(o => o.OrderDate, o => o.ShippedDate ?? Unspecified)));
        Assert.IsType<InvalidOperationException>(exception);
        Assert.StartsWith("Cannot write DateTime", exception.Message);
        Assert.Equal(Utc, collection.Find(FilterDefinition<Order>.Empty).Single().OrderDate);
    }
#endif

    [Fact]
    public void Owned_entity_and_owned_collection_non_utc_throw()
    {
        var collection = Database.CreateCollection<Order>();

        using (var db = SingleEntityDbContext.Create(collection, ConfigureOrder))
        {
            db.Entities.Add(new Order {OrderDate = Utc, Shipment = new Shipment {Dispatched = Unspecified}});
            AssertRejected(() => db.SaveChanges(), "Shipment.Dispatched");
        }

        using (var db = SingleEntityDbContext.Create(collection, ConfigureOrder))
        {
            db.Entities.Add(
                new Order
                {
                    OrderDate = Utc,
                    Lines = [new Line {Packed = Utc}, new Line {Packed = Local}]
                });
            AssertRejected(() => db.SaveChanges());
        }

        Assert.Equal(0, collection.CountDocuments(FilterDefinition<Order>.Empty));

        using (var db = SingleEntityDbContext.Create(collection, ConfigureOrder))
        {
            db.Entities.Add(
                new Order
                {
                    OrderDate = Utc,
                    Shipment = new Shipment {Dispatched = Utc},
                    Lines = [new Line {Packed = Utc}, new Line {Packed = Utc.AddHours(1)}]
                });
            db.SaveChanges();
        }

        using var read = SingleEntityDbContext.Create(collection, ConfigureOrder);
        var order = read.Entities.Single();
        Assert.Equal(Utc, order.Shipment!.Dispatched);
        Assert.Equal(DateTimeKind.Utc, order.Shipment.Dispatched.Kind);
        Assert.Equal([Utc, Utc.AddHours(1)], order.Lines.Select(l => l.Packed).ToArray());
    }

    [Fact]
    public void DateTime_collection_and_array_elements_non_utc_throw()
    {
        var collection = Database.CreateCollection<Order>();

        using (var db = SingleEntityDbContext.Create(collection, ConfigureOrder))
        {
            db.Entities.Add(new Order {OrderDate = Utc, Reminders = [Utc, Unspecified]});
            // The message names the property holding the elements.
            AssertRejected(() => db.SaveChanges(), "'Order.Reminders' with Kind=Unspecified");
        }

        using (var db = SingleEntityDbContext.Create(collection, ConfigureOrder))
        {
            db.Entities.Add(new Order {OrderDate = Utc, Milestones = [Utc, Local]});
            AssertRejected(() => db.SaveChanges(), "'Order.Milestones' with Kind=Local");
        }

        using (var db = SingleEntityDbContext.Create(collection, ConfigureOrder))
        {
            db.Entities.Add(new Order {OrderDate = Utc, Snoozes = [null, Unspecified]});
            AssertRejected(() => db.SaveChanges(), "'Order.Snoozes' with Kind=Unspecified");
        }

        Assert.Equal(0, collection.CountDocuments(FilterDefinition<Order>.Empty));

        using (var db = SingleEntityDbContext.Create(collection, ConfigureOrder))
        {
            db.Entities.Add(
                new Order
                {
                    OrderDate = Utc, Reminders = [Utc, Utc.AddDays(1)], Milestones = [Utc, Utc.AddDays(2)], Snoozes = [null, Utc]
                });
            db.SaveChanges();
        }

        using var read = SingleEntityDbContext.Create(collection, ConfigureOrder);
        var order = read.Entities.Single();
        Assert.Equal([Utc, Utc.AddDays(1)], order.Reminders);
        Assert.Equal([Utc, Utc.AddDays(2)], order.Milestones);
        Assert.Equal([null, Utc], order.Snoozes);
        Assert.All(order.Reminders, r => Assert.Equal(DateTimeKind.Utc, r.Kind));
    }

    private class LocalKindOrder : BaseIdEntity
    {
        public DateTime OrderDate { get; set; }
        public List<DateTime> Reminders { get; set; } = [];
    }

    [Fact]
    public void Local_kind_property_accepts_local_and_rejects_unspecified()
    {
        var collection = Database.CreateCollection<LocalKindOrder>();
        static void Configure(ModelBuilder mb)
            => mb.Entity<LocalKindOrder>().Property(o => o.OrderDate).HasDateTimeKind(DateTimeKind.Local);

        using (var db = SingleEntityDbContext.Create(collection, Configure))
        {
            db.Entities.Add(new LocalKindOrder {OrderDate = Local});
            db.SaveChanges();
        }

        using (var read = SingleEntityDbContext.Create(collection, Configure))
        {
            var stored = read.Entities.Single().OrderDate;
            Assert.Equal(Local.ToUniversalTime(), stored.ToUniversalTime());
        }

        using (var db = SingleEntityDbContext.Create(collection, Configure))
        {
            db.Entities.Add(new LocalKindOrder {OrderDate = Unspecified});
            AssertRejected(() => db.SaveChanges());
        }
    }

    [Fact]
    public void Local_kind_exemption_does_not_extend_to_collection_elements()
    {
        var collection = Database.CreateCollection<LocalKindOrder>();
        static void Configure(ModelBuilder mb)
            => mb.Entity<LocalKindOrder>().Property(o => o.OrderDate).HasDateTimeKind(DateTimeKind.Local);

        using var db = SingleEntityDbContext.Create(collection, Configure);
        db.Entities.Add(new LocalKindOrder {OrderDate = Local, Reminders = [Local]});

        // Intentional: the HasDateTimeKind(Local) exemption applies to the property's own value only (OrderDate above is
        // a Local value on a Local-kind property). Elements of a collection property are created without the property's
        // DateTimeKind configuration, so they always get the default strict serializer, as before this feature; the
        // message names the property all the same.
        AssertRejected(() => db.SaveChanges(), "'LocalKindOrder.Reminders' with Kind=Local");
    }

    private class AttributedOrder : BaseIdEntity
    {
        [BsonDateTimeOptions(Kind = DateTimeKind.Local)]
        public DateTime When { get; set; }
    }

    [Fact]
    public void BsonDateTimeOptions_local_attribute_accepts_local()
    {
        var collection = Database.CreateCollection<AttributedOrder>();

        using (var db = SingleEntityDbContext.Create(collection))
        {
            db.Entities.Add(new AttributedOrder {When = Local});
            db.SaveChanges();
        }

        using var read = SingleEntityDbContext.Create(collection);
        Assert.Equal(Local.ToUniversalTime(), read.Entities.Single().When.ToUniversalTime());
    }

    private class ConvertedOrder : BaseIdEntity
    {
        public DateTime When { get; set; }
    }

    [Fact]
    public void DateTime_with_value_converter_to_DateTime_is_validated()
    {
        var utcCollection = Database.CreateCollection<ConvertedOrder>("utc");
        static void ConfigureUtc(ModelBuilder mb)
            => mb.Entity<ConvertedOrder>().Property(o => o.When).HasConversion(v => v.AddDays(1), v => v.AddDays(-1));

        using (var db = SingleEntityDbContext.Create(utcCollection, ConfigureUtc))
        {
            db.Entities.Add(new ConvertedOrder {When = Utc});
            db.SaveChanges();
        }

        using (var read = SingleEntityDbContext.Create(utcCollection, ConfigureUtc))
        {
            Assert.Equal(Utc, read.Entities.Single().When);
        }

        var badCollection = Database.CreateCollection<ConvertedOrder>("bad");
        static void ConfigureBad(ModelBuilder mb)
            => mb.Entity<ConvertedOrder>().Property(o => o.When)
                .HasConversion(v => DateTime.SpecifyKind(v, DateTimeKind.Unspecified), v => v);

        using var bad = SingleEntityDbContext.Create(badCollection, ConfigureBad);
        bad.Entities.Add(new ConvertedOrder {When = Utc});
        AssertRejected(() => bad.SaveChanges(), "ConvertedOrder.When");
    }
}
