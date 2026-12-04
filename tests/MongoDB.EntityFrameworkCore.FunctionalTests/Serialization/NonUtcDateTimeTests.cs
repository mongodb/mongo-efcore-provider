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
using MongoDB.Driver;
using MongoDB.EntityFrameworkCore.Extensions;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Serialization;

public class NonUtcDateTimeTests(TemporaryDatabaseFixture database) : BaseSerializationTests(database)
{
    private static readonly DateTime Unspecified = new(2008, 10, 24, 12, 0, 0, DateTimeKind.Unspecified);
    private static readonly DateTime Local = new(2008, 10, 24, 12, 0, 0, DateTimeKind.Local);
    private static readonly DateTime Utc = new(2008, 10, 24, 12, 0, 0, DateTimeKind.Utc);

    private class Order : BaseIdEntity
    {
        public DateTime OrderDate { get; set; }
        public DateTime? ShippedDate { get; set; }
        public string Status { get; set; } = "new";
    }

    private static void AssertRejected(Action action)
    {
        // The driver may wrap what the serializer throws, so look for ours anywhere in the chain.
        var exception = Record.Exception(action);
        Assert.NotNull(exception);
        for (var e = exception; e != null; e = e.InnerException)
        {
            if (e is InvalidOperationException && e.Message.Contains("AllowNonUtcDateTimes"))
            {
                return;
            }
        }

        Assert.Fail($"Expected the non-Utc DateTime rejection but got: {exception}");
    }

    private static Action<DbContextOptionsBuilder> AllowNonUtc(IMongoCollection<Order> collection)
        => o => o.UseMongoDB(
            collection.Database.Client, collection.Database.DatabaseNamespace.DatabaseName, m => m.AllowNonUtcDateTimes());

    [Theory]
    [InlineData(DateTimeKind.Unspecified)]
    [InlineData(DateTimeKind.Local)]
    public void Insert_throws_for_non_utc(DateTimeKind kind)
    {
        var collection = Database.CreateCollection<Order>();
        using var db = SingleEntityDbContext.Create(collection);
        db.Entities.Add(new Order {OrderDate = DateTime.SpecifyKind(Utc, kind)});

        AssertRejected(() => db.SaveChanges());
        Assert.Equal(0, collection.CountDocuments(FilterDefinition<Order>.Empty));
    }

    [Fact]
    public async Task InsertAsync_throws_for_non_utc()
    {
        var collection = Database.CreateCollection<Order>();
        using var db = SingleEntityDbContext.Create(collection);
        db.Entities.Add(new Order {OrderDate = Unspecified});

        var exception = await Record.ExceptionAsync(() => db.SaveChangesAsync());
        Assert.NotNull(exception);
        Assert.Contains("AllowNonUtcDateTimes", exception.ToString());
    }

    [Fact]
    public void Insert_of_utc_round_trips_exactly_with_Kind_Utc()
    {
        var collection = Database.CreateCollection<Order>();
        using (var db = SingleEntityDbContext.Create(collection))
        {
            db.Entities.Add(new Order {OrderDate = Utc});
            db.SaveChanges();
        }

        using var read = SingleEntityDbContext.Create(collection);
        var order = read.Entities.Single();
        Assert.Equal(Utc, order.OrderDate);
        Assert.Equal(DateTimeKind.Utc, order.OrderDate.Kind);
    }

    [Fact]
    public void A_bad_entity_among_good_ones_writes_nothing()
    {
        var collection = Database.CreateCollection<Order>();
        using var db = SingleEntityDbContext.Create(collection);
        db.Entities.Add(new Order {OrderDate = Utc});
        db.Entities.Add(new Order {OrderDate = Unspecified});
        db.Entities.Add(new Order {OrderDate = Utc});

        AssertRejected(() => db.SaveChanges());
        Assert.Equal(0, collection.CountDocuments(FilterDefinition<Order>.Empty));
    }

    [Fact]
    public void Update_to_non_utc_throws_and_leaves_the_stored_value()
    {
        var collection = Database.CreateCollection<Order>();
        using (var seed = SingleEntityDbContext.Create(collection))
        {
            seed.Entities.Add(new Order {OrderDate = Utc});
            seed.SaveChanges();
        }

        using var db = SingleEntityDbContext.Create(collection);
        var order = db.Entities.Single();
        // A different instant: DateTime equality ignores Kind, so changing only the Kind would not be detected as a change.
        order.OrderDate = Unspecified.AddHours(1);

        AssertRejected(() => db.SaveChanges());

        using var read = SingleEntityDbContext.Create(collection);
        Assert.Equal(Utc, read.Entities.Single().OrderDate);
    }

    [Fact]
    public void Unmodified_non_utc_property_is_not_validated_when_another_property_changes()
    {
        var collection = Database.CreateCollection<Order>();
        using (var seed = SingleEntityDbContext.Create(collection))
        {
            seed.Entities.Add(new Order {OrderDate = Utc});
            seed.SaveChanges();
        }

        using var db = SingleEntityDbContext.Create(collection);
        var order = db.Entities.Single();
        order.OrderDate = Unspecified.AddHours(1);
        db.Entry(order).Property(e => e.OrderDate).IsModified = false;
        order.Status = "shipped";

        db.SaveChanges();

        using var read = SingleEntityDbContext.Create(collection);
        var stored = read.Entities.Single();
        Assert.Equal("shipped", stored.Status);
        Assert.Equal(Utc, stored.OrderDate);
    }

    [Fact]
    public void Nullable_null_is_accepted_and_non_utc_value_is_rejected()
    {
        var collection = Database.CreateCollection<Order>();
        using (var db = SingleEntityDbContext.Create(collection))
        {
            db.Entities.Add(new Order {OrderDate = Utc, ShippedDate = null});
            db.SaveChanges();
        }

        using var bad = SingleEntityDbContext.Create(collection);
        bad.Entities.Add(new Order {OrderDate = Utc, ShippedDate = Unspecified});
        AssertRejected(() => bad.SaveChanges());
    }

    [Theory]
    [InlineData(DateTimeKind.Unspecified)]
    [InlineData(DateTimeKind.Local)]
    [InlineData(DateTimeKind.Utc)]
    public void Default_MinValue_and_MaxValue_are_accepted(DateTimeKind kind)
    {
        var collection = Database.CreateCollection<Order>();
        using var db = SingleEntityDbContext.Create(collection);
        db.Entities.Add(new Order {OrderDate = default});
        db.Entities.Add(new Order {OrderDate = DateTime.SpecifyKind(DateTime.MinValue, kind)});
        db.Entities.Add(new Order {OrderDate = DateTime.SpecifyKind(DateTime.MaxValue, kind)});

        db.SaveChanges();
    }

    [Fact]
    public void Opt_out_restores_conversion_through_the_host_time_zone()
    {
        var collection = Database.CreateCollection<Order>();
        using (var db = SingleEntityDbContext.Create(collection, optionsBuilderAction: AllowNonUtc(collection)))
        {
            db.Entities.Add(new Order {OrderDate = Unspecified});
            db.Entities.Add(new Order {OrderDate = Local});
            // Reaching here without the rejection exception proves the opt-out serializer path was taken, even
            // when the host time zone is UTC and the stored values cannot discriminate.
            db.SaveChanges();
        }

        var stored = collection.Find(FilterDefinition<Order>.Empty).ToList().Select(o => o.OrderDate).ToList();
        Assert.Contains(Unspecified.ToUniversalTime(), stored);
        Assert.Contains(Local.ToUniversalTime(), stored);
    }

    [Fact]
    public void A_context_with_the_opt_out_and_one_without_behave_independently()
    {
        var collection = Database.CreateCollection<Order>();
        using var lenient = SingleEntityDbContext.Create(collection, optionsBuilderAction: AllowNonUtc(collection));
        using var strict = SingleEntityDbContext.Create(collection);

        lenient.Entities.Add(new Order {OrderDate = Unspecified});
        lenient.SaveChanges();

        strict.Entities.Add(new Order {OrderDate = Unspecified});
        AssertRejected(() => strict.SaveChanges());
    }
}
