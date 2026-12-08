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

using System.Globalization;
using System.Linq.Expressions;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using MongoDB.Driver;
using MongoDB.EntityFrameworkCore.Diagnostics;
using static MongoDB.EntityFrameworkCore.FunctionalTests.Serialization.NonUtcDateTimeTestHelpers;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Serialization;

/// <summary>
/// Query shapes that put two <see cref="DateTime"/> operands side by side, or a <see cref="DateTime"/> value next to a value
/// whose serializer the driver chooses. Every shape runs with the default (strict) options and with
/// <c>AllowNonUtcDateTimes()</c>: with Utc data both must translate and return the same rows; with a non-Utc value the strict
/// options must reject it and the opt-out must not.
/// </summary>
public class NonUtcDateTimeQueryShapeTests(TemporaryDatabaseFixture database) : BaseSerializationTests(database)
{
    private static readonly DateTime B = new(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private class Event : BaseIdEntity
    {
        public string Name { get; set; } = "";
        public int Count { get; set; }
        public DateTime Date { get; set; }
        public DateTime Other { get; set; }
        public DateTime? NDate { get; set; }
        public Slot Owned { get; set; } = new();
        public DateTimeOffset Offset { get; set; }
    }

    private class Slot
    {
        public DateTime When { get; set; }
    }

    private static void ConfigureEvent(ModelBuilder mb)
        => mb.Entity<Event>(b =>
        {
            b.OwnsOne(e => e.Owned);
            b.Property<DateTime>("ShadowDate");
        });

    private IMongoCollection<Event> SeedEvents(object? variant = null, [CallerMemberName] string? name = null)
    {
        var collection = Database.CreateCollection<Event>(name, variant);
        using var db = SingleEntityDbContext.Create(collection, ConfigureEvent);
        Add("a", 1, B, B, B.AddDays(5), B.AddDays(-1), B, new DateTimeOffset(B));
        Add("b", 2, B.AddDays(1), B, null, B.AddDays(5), B.AddDays(2), new DateTimeOffset(2020, 1, 2, 3, 0, 0, TimeSpan.FromHours(2)));
        Add("c", 3, B.AddDays(3), B.AddDays(4), B.AddDays(3), B.AddDays(3), B.AddDays(3), new DateTimeOffset(B.AddDays(3)));
        db.SaveChanges();
        return collection;

        void Add(string n, int count, DateTime date, DateTime other, DateTime? nDate, DateTime when, DateTime shadow, DateTimeOffset offset)
        {
            var entity = new Event
            {
                Name = n, Count = count, Date = date, Other = other, NDate = nDate, Owned = new Slot {When = when}, Offset = offset
            };
            db.Entities.Add(entity);
            db.Entry(entity).Property("ShadowDate").CurrentValue = shadow;
        }
    }

    private static SingleEntityDbContext<Event> Context(IMongoCollection<Event> collection, bool allowNonUtc)
        => SingleEntityDbContext.Create(collection, ConfigureEvent, optionsBuilderAction: allowNonUtc ? AllowNonUtc(collection) : null);

    private static string[] Names(IQueryable<Event> query)
        => query.Select(e => e.Name).AsEnumerable().Order().ToArray();

    // Property against property: the driver needs both operands of a comparison, conditional or coalesce to have equal
    // serializers, so the field serializers must be the driver's own whatever the options.

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Where_property_compared_to_property(bool allowNonUtc)
    {
        var collection = SeedEvents(allowNonUtc);
        using var db = Context(collection, allowNonUtc);

        Assert.Equal(["a"], Names(db.Entities.Where(e => e.Date == e.Other)));
        Assert.Equal(["b"], Names(db.Entities.Where(e => e.Date > e.Other)));
        Assert.Equal(["c"], Names(db.Entities.Where(e => e.Date == e.NDate)));
        Assert.Equal(["a"], Names(db.Entities.Where(e => e.Date > e.Owned.When)));
        Assert.Equal(["a", "c"], Names(db.Entities.Where(e => e.Date == EF.Property<DateTime>(e, "ShadowDate"))));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Select_comparison_conditional_and_coalesce_of_properties(bool allowNonUtc)
    {
        var collection = SeedEvents(allowNonUtc);
        using var db = Context(collection, allowNonUtc);

        var compared = db.Entities.Select(e => new {e.Name, Later = e.Date > e.Other}).AsEnumerable().OrderBy(r => r.Name).ToArray();
        Assert.Equal([false, true, false], compared.Select(r => r.Later));

        var chosen = db.Entities.Select(e => new {e.Name, D = e.Count > 1 ? e.Date : e.Other}).AsEnumerable().OrderBy(r => r.Name)
            .ToArray();
        Assert.Equal([B, B.AddDays(1), B.AddDays(3)], chosen.Select(r => r.D));

        var coalesced = db.Entities.Select(e => new {e.Name, D = e.NDate ?? e.Date}).AsEnumerable().OrderBy(r => r.Name).ToArray();
        Assert.Equal([B.AddDays(5), B.AddDays(1), B.AddDays(3)], coalesced.Select(r => r.D));

        Assert.Equal(["b", "c", "a"], db.Entities.OrderBy(e => e.NDate ?? e.Date).Select(e => e.Name).ToArray());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Where_computed_DateTime_compared_to_property(bool allowNonUtc)
    {
        var collection = SeedEvents(allowNonUtc);
        using var db = Context(collection, allowNonUtc);
        var start = B;

        Assert.Equal(["a", "b"], Names(db.Entities.Where(e => e.Date.AddDays(1) > e.Other)));
        Assert.Equal(["c"], Names(db.Entities.Where(e => start.AddDays(e.Count) == e.Date)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Owned_entity_equality_compares_the_values_of_the_instance(bool allowNonUtc)
    {
        var collection = SeedEvents(allowNonUtc);
        using var db = Context(collection, allowNonUtc);
        var slot = new Slot {When = B.AddDays(-1)};

        Assert.Equal(["a"], Names(db.Entities.Where(e => e.Owned == slot)));
    }

    [Theory]
    [InlineData(DateTimeKind.Unspecified)]
    [InlineData(DateTimeKind.Local)]
    public void Owned_entity_equality_rejects_a_non_utc_value_in_the_instance(DateTimeKind kind)
    {
        var collection = SeedEvents(kind);
        using var db = Context(collection, allowNonUtc: false);
        var slot = new Slot {When = DateTime.SpecifyKind(B.AddDays(-1), kind)};

        // The provider rewrites the comparison into one per property, comparing each with a constant from the instance.
        AssertRejected(() => db.Entities.Where(e => e.Owned == slot).ToList(), "Slot.When");
    }

    // Values whose serializer the driver chooses: the provider must check them itself.

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Utc_values_next_to_driver_serialized_operands_translate(bool allowNonUtc)
    {
        var collection = SeedEvents(allowNonUtc);
        using var db = Context(collection, allowNonUtc);
        var u = B.AddDays(1);
        var instant = new DateTime(2020, 1, 2, 1, 0, 0, DateTimeKind.Utc);
        var wallClock = new DateTime(2020, 1, 2, 3, 0, 0, DateTimeKind.Utc);

        Assert.Equal(["b", "c"], Names(db.Entities.Where(e => e.Date.AddDays(1) > u)));
        Assert.Equal(["b"], Names(db.Entities.Where(e => e.Offset.UtcDateTime == instant)));
        Assert.Equal(["b"], Names(db.Entities.Where(e => e.Offset.DateTime == wallClock)));
    }

    [Theory]
    [InlineData(DateTimeKind.Unspecified)]
    [InlineData(DateTimeKind.Local)]
    public void Non_utc_value_next_to_driver_serialized_operand_is_rejected(DateTimeKind kind)
    {
        var collection = SeedEvents(kind);
        using var db = Context(collection, allowNonUtc: false);
        var u = DateTime.SpecifyKind(B.AddDays(1), kind);

        AssertRejected(() => db.Entities.Where(e => e.Date.AddDays(1) > u).ToList(), $"Kind={kind}");
        AssertRejected(() => db.Entities.Where(e => u.AddDays(e.Count) == e.Date).ToList(), $"Kind={kind}");
        AssertRejected(() => db.Entities.Where(e => e.Offset.UtcDateTime == u).ToList(), $"Kind={kind}");
        AssertRejected(() => db.Entities.Where(e => e.Count > 1 ? e.Date > u : e.Other > u).ToList(), $"Kind={kind}");
    }

    [Theory]
    [InlineData(DateTimeKind.Unspecified)]
    [InlineData(DateTimeKind.Local)]
    public void Opt_out_sends_non_utc_values_next_to_driver_serialized_operands_converted_through_the_host_zone(DateTimeKind kind)
    {
        var collection = SeedEvents(kind);
        using var lenient = Context(collection, allowNonUtc: true);
        using var strict = Context(collection, allowNonUtc: false);
        var u = DateTime.SpecifyKind(B.AddDays(1), kind);
        var converted = u.ToUniversalTime();

        Assert.Equal(
            Names(strict.Entities.Where(e => e.Date.AddDays(1) > converted)),
            Names(lenient.Entities.Where(e => e.Date.AddDays(1) > u)));
        Assert.Equal(
            Names(strict.Entities.Where(e => converted.AddDays(e.Count) == e.Date)),
            Names(lenient.Entities.Where(e => u.AddDays(e.Count) == e.Date)));
        Assert.Equal(
            Names(strict.Entities.Where(e => e.Offset.UtcDateTime == converted)),
            Names(lenient.Entities.Where(e => e.Offset.UtcDateTime == u)));
    }

    [Fact]
    public void DateTimeOffset_wall_clock_comparison_rejects_Local_and_takes_Unspecified_as_a_wall_clock_value()
    {
        var collection = SeedEvents();
        using var db = Context(collection, allowNonUtc: false);

        // DateTimeOffset.DateTime is itself Unspecified: an Unspecified value is compared as the same wall-clock value,
        // with no host time zone involved (EF-473), so it is accepted.
        var wallClock = new DateTime(2020, 1, 2, 3, 0, 0, DateTimeKind.Unspecified);
        Assert.Equal(["b"], Names(db.Entities.Where(e => e.Offset.DateTime == wallClock)));

        // A Local value would be converted through the host time zone.
        var local = DateTime.SpecifyKind(wallClock, DateTimeKind.Local);
        AssertRejected(() => db.Entities.Where(e => e.Offset.DateTime == local).ToList(), "Kind=Local");
    }

    // A value that the driver evaluates (it reads nothing from the documents) and compares with DateTimeOffset.DateTime or
    // .Date is taken as a wall-clock value too, exactly like the same value captured in a variable. Row "b" has the wall clock
    // 2020-01-02 03:00 (+02:00); converting 03:00 through a host time zone other than UTC would find no row.

    private (string[] Names, string Mql) NamesAndMql(
        IMongoCollection<Event> collection, bool allowNonUtc, Func<IQueryable<Event>, IQueryable<Event>> query)
    {
        var (loggerFactory, spy) = SpyLoggerProvider.Create();
        using var db = SingleEntityDbContext.Create(
            collection, loggerFactory, ConfigureEvent, optionsBuilderAction: allowNonUtc ? AllowNonUtc(collection) : null,
            sensitiveDataLogging: true);
        var names = query(db.Entities).AsEnumerable().Select(e => e.Name).Order().ToArray();
        return (names, spy.GetLogMessageByEventId(MongoEventId.ExecutedMqlQuery));
    }

    [Fact]
    public void Value_evaluated_by_the_driver_compared_with_a_DateTimeOffset_wall_clock_is_taken_as_a_wall_clock_value()
    {
        var collection = SeedEvents();
        var wallClock = new DateTime(2020, 1, 2, 3, 0, 0);
        var wallDate = new DateTime(2020, 1, 2);
        var earlier = new DateTime(2020, 1, 2, 2, 0, 0);

        // The same query with the value written in it and with the value captured: the same rows and the same MQL.
        AssertSame(e => e.Offset.DateTime == new DateTime(2020, 1, 2, 3, 0, 0), e => e.Offset.DateTime == wallClock, ["b"]);
        AssertSame(e => new DateTime(2020, 1, 2, 3, 0, 0) == e.Offset.DateTime, e => wallClock == e.Offset.DateTime, ["b"]);
        AssertSame(e => e.Offset.Date == new DateTime(2020, 1, 2), e => e.Offset.Date == wallDate, ["b"]);
        AssertSame(e => e.Offset.DateTime < new DateTime(2020, 1, 2, 2, 0, 0), e => e.Offset.DateTime < earlier, ["a"]);
        AssertSame(
            e => e.Offset.DateTime == new DateTimeOffset(2020, 1, 2, 3, 0, 0, TimeSpan.FromHours(5)).DateTime,
            e => e.Offset.DateTime == wallClock,
            ["b"]);

        using var db = Context(collection, allowNonUtc: false);
        Assert.Equal(["a", "b", "c"], Names(db.Entities.Where(e => e.Offset.DateTime < DateTimeOffset.UtcNow.DateTime)));
        Assert.Equal(["a", "b", "c"], Names(db.Entities.Where(e => e.Offset.Date < DateTimeOffset.UtcNow.Date)));

        void AssertSame(Expression<Func<Event, bool>> evaluated, Expression<Func<Event, bool>> captured, string[] expected)
        {
            var (evaluatedNames, evaluatedMql) = NamesAndMql(collection, allowNonUtc: false, q => q.Where(evaluated));
            var (capturedNames, capturedMql) = NamesAndMql(collection, allowNonUtc: false, q => q.Where(captured));
            Assert.Equal(expected, capturedNames);
            Assert.Equal(expected, evaluatedNames);
            Assert.Equal(capturedMql, evaluatedMql);
        }
    }

    [Fact]
    public void Local_value_evaluated_by_the_driver_compared_with_a_DateTimeOffset_wall_clock_is_rejected()
    {
        var collection = SeedEvents();
        using var db = Context(collection, allowNonUtc: false);

        AssertRejected(() => db.Entities.Where(e => e.Offset.DateTime < DateTime.Now).ToList(), "Kind=Local");
        AssertRejected(() => db.Entities.Where(e => e.Offset.Date == DateTime.Today).ToList(), "Kind=Local");
        AssertRejected(() => db.Entities.Where(e => DateTime.Now > e.Offset.DateTime).ToList(), "Kind=Local");
        AssertRejected(() => db.Entities.Where(e => e.Offset.DateTime < DateTimeOffset.Now.LocalDateTime).ToList(), "Kind=Local");

        // Compared with a DateTime property, not a wall clock: an Unspecified value is rejected there.
        AssertRejected(() => db.Entities.Where(e => e.Date < DateTimeOffset.UtcNow.DateTime).ToList(), "Event.Date");
    }

    [Fact]
    public void Opt_out_sends_a_value_evaluated_by_the_driver_compared_with_a_DateTimeOffset_wall_clock_through_the_host_zone()
    {
        var collection = SeedEvents();
        // What the driver does with an Unspecified value: convert it as if it were Local.
        var hostConverted = new DateTime(2020, 1, 2, 3, 0, 0).ToUniversalTime();
        var hostConvertedDate = new DateTime(2020, 1, 2).ToUniversalTime();

        var (lenient, lenientMql) = NamesAndMql(
            collection, allowNonUtc: true, q => q.Where(e => e.Offset.DateTime == new DateTime(2020, 1, 2, 3, 0, 0)));
        var (strict, strictMql) = NamesAndMql(collection, allowNonUtc: false, q => q.Where(e => e.Offset.DateTime == hostConverted));
        Assert.Equal(strict, lenient);
        Assert.Equal(strictMql, lenientMql);

        (lenient, lenientMql) = NamesAndMql(collection, allowNonUtc: true, q => q.Where(e => e.Offset.Date == new DateTime(2020, 1, 2)));
        (strict, strictMql) = NamesAndMql(collection, allowNonUtc: false, q => q.Where(e => e.Offset.Date == hostConvertedDate));
        Assert.Equal(strict, lenient);
        Assert.Equal(strictMql, lenientMql);
    }

    // A sequence of DateTime values used with Contains is checked by enumerating it. One that is not a collection (an iterator,
    // which may be one-shot or run code each time) is enumerated once into a list, which is checked and sent in its place, so
    // the driver sees the values checked; a collection is checked and sent as it is.

    private static IEnumerable<T> Drain<T>(Queue<T> queue)
    {
        while (queue.TryDequeue(out var value))
        {
            yield return value;
        }
    }

    private static IEnumerable<T> Counted<T>(StrongBox<int> enumerations, T[] values)
    {
        enumerations.Value++;
        foreach (var value in values)
        {
            yield return value;
        }
    }

    // Counts the passes over it, whether by enumerating or by copying.
    private sealed class CountingCollection(params DateTime[] values) : ICollection<DateTime>
    {
        public int Passes { get; private set; }

        public IEnumerator<DateTime> GetEnumerator()
        {
            Passes++;
            return ((IEnumerable<DateTime>)values).GetEnumerator();
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();

        void ICollection<DateTime>.CopyTo(DateTime[] array, int arrayIndex)
        {
            Passes++;
            values.CopyTo(array, arrayIndex);
        }

        int ICollection<DateTime>.Count => values.Length;
        bool ICollection<DateTime>.IsReadOnly => true;
        bool ICollection<DateTime>.Contains(DateTime item) => values.Contains(item);
        void ICollection<DateTime>.Add(DateTime item) => throw new NotSupportedException();
        void ICollection<DateTime>.Clear() => throw new NotSupportedException();
        bool ICollection<DateTime>.Remove(DateTime item) => throw new NotSupportedException();
    }

    // A sequence of its own type, which a list cannot stand for, that yields its values only the first time it is enumerated.
    private sealed class OneShotSequence(params DateTime[] values) : IEnumerable<DateTime>
    {
        public int Passes { get; private set; }

        public IEnumerator<DateTime> GetEnumerator()
            => (++Passes == 1 ? values : []).AsEnumerable().GetEnumerator();

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private static DateTime CountKey(StrongBox<int> calls, DateTime value)
    {
        calls.Value++;
        return value;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Contains_with_a_one_shot_sequence_of_DateTime_values_finds_the_rows(bool allowNonUtc)
    {
        var collection = SeedEvents(allowNonUtc);
        using var db = Context(collection, allowNonUtc);
        var dates = new Queue<DateTime>([B, B.AddDays(3)]);
        var nullableDates = new Queue<DateTime?>([B.AddDays(5), null]);

        Assert.Equal(["a", "c"], Names(db.Entities.Where(e => Drain(dates).Contains(e.Date))));
        Assert.Equal(["a", "b"], Names(db.Entities.Where(e => Drain(nullableDates).Contains(e.NDate))));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_sequence_of_DateTime_values_that_is_not_a_collection_is_enumerated_once_per_execution(bool allowNonUtc)
    {
        var collection = SeedEvents(allowNonUtc);
        using var db = Context(collection, allowNonUtc);
        var enumerations = new StrongBox<int>();
        var values = new[] {B, B.AddDays(3)};
        DateTime?[] nullableValues = [B.AddDays(5), null];

        Assert.Equal(["a", "c"], Names(db.Entities.Where(e => Counted(enumerations, values).Contains(e.Date))));
        Assert.Equal(1, enumerations.Value);

        enumerations.Value = 0;
        Assert.Equal(["a", "b"], Names(db.Entities.Where(e => Counted(enumerations, nullableValues).Contains(e.NDate))));
        Assert.Equal(1, enumerations.Value);

        // A sequence of a type of its own, which a list cannot stand for, is sent as the sequence the method takes.
        var custom = new OneShotSequence(B, B.AddDays(3));
        Assert.Equal(["a", "c"], Names(db.Entities.Where(e => custom.Contains(e.Date))));
        Assert.Equal(1, custom.Passes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_ordered_sequence_of_DateTime_values_is_enumerated_once_per_execution(bool allowNonUtc)
    {
        var collection = SeedEvents(allowNonUtc);
        using var db = Context(collection, allowNonUtc);

        // An IOrderedEnumerable<DateTime>, which a list cannot stand for either. Sorting runs the key selector once per element
        // and pass.
        var keyCalls = new StrongBox<int>();
        var ordered = new[] {B.AddDays(3), B}.OrderBy(d => CountKey(keyCalls, d));
        Assert.Equal(["a", "c"], Names(db.Entities.Where(e => ordered.Contains(e.Date))));
        Assert.Equal(2, keyCalls.Value);
    }

    [Fact]
    public void A_one_shot_sequence_with_a_non_utc_element_is_rejected()
    {
        var collection = SeedEvents();
        using var db = Context(collection, allowNonUtc: false);
        var dates = new Queue<DateTime>([B, Unspecified]);
        var nullableDates = new Queue<DateTime?>([null, Local]);

        var custom = new OneShotSequence(B, Unspecified);
        var ordered = new[] {Local, B}.OrderBy(d => d);

        AssertRejected(() => db.Entities.Where(e => Drain(dates).Contains(e.Date)).ToList(), "Kind=Unspecified");
        AssertRejected(() => db.Entities.Where(e => Drain(nullableDates).Contains(e.NDate)).ToList(), "Kind=Local");
        AssertRejected(() => db.Entities.Where(e => custom.Contains(e.Date)).ToList(), "Kind=Unspecified");
        AssertRejected(() => db.Entities.Where(e => ordered.Contains(e.Date)).ToList(), "Kind=Local");
    }

    // A list of objects is checked the same way: each element that is a DateTime.

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Contains_with_a_list_of_objects_holding_DateTime_values(bool allowNonUtc)
    {
        var collection = SeedEvents(allowNonUtc);
        using var db = Context(collection, allowNonUtc);
        object[] array = [B, B.AddDays(3)];
        IEnumerable<object> sequence = new List<object> {B.AddDays(1)};
        var oneShot = new Queue<object>([B, B.AddDays(1)]);

        Assert.Equal(["a", "c"], Names(db.Entities.Where(e => array.Contains((object)e.Date))));
        Assert.Equal(["b"], Names(db.Entities.Where(e => sequence.Contains((object)e.Date))));
        Assert.Equal(["a", "b"], Names(db.Entities.Where(e => Drain(oneShot).Contains((object)e.Date))));
    }

    [Fact]
    public void Contains_with_a_list_of_objects_holding_a_non_utc_DateTime_is_rejected()
    {
        var collection = SeedEvents();
        using var db = Context(collection, allowNonUtc: false);
        object[] array = [B, Local];
        IEnumerable<object> sequence = new List<object> {Unspecified};

        AssertRejected(() => db.Entities.Where(e => array.Contains((object)e.Date)).ToList(), "Kind=Local");
        AssertRejected(() => db.Entities.Where(e => sequence.Contains((object)e.Date)).ToList(), "Kind=Unspecified");

        var oneShot = new Queue<object>([Local]);
        AssertRejected(() => db.Entities.Where(e => Drain(oneShot).Contains((object)e.Date)).ToList(), "Kind=Local");
    }

    [Fact]
    public void Opt_out_sends_a_list_of_objects_holding_non_utc_DateTime_values_through_the_host_zone()
    {
        var collection = SeedEvents();
        using var lenient = Context(collection, allowNonUtc: true);
        using var strict = Context(collection, allowNonUtc: false);
        object[] local = [DateTime.SpecifyKind(B, DateTimeKind.Local)];
        object[] localAsUtc = [DateTime.SpecifyKind(B, DateTimeKind.Local).ToUniversalTime()];

        Assert.Equal(
            Names(strict.Entities.Where(e => localAsUtc.Contains((object)e.Date))),
            Names(lenient.Entities.Where(e => local.Contains((object)e.Date))));
    }

    // A sequence class with a Contains method of its own. Where it is the receiver of that method it is sent as it is (it is
    // checked, and then enumerated again by the driver); where it is passed to a LINQ method it is sent as the checked list.
    // EF Core uses one node for every use of the same captured variable, so one query can do both.

    private sealed class WithOwnContains(params DateTime[] values) : IEnumerable<DateTime>
    {
        public bool Contains(DateTime value) => values.Contains(value);

        public IEnumerator<DateTime> GetEnumerator() => ((IEnumerable<DateTime>)values).GetEnumerator();

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private sealed class ObjectsWithOwnContains(params object[] values) : IEnumerable<object>
    {
        public bool Contains(object value) => values.Contains(value);

        public IEnumerator<object> GetEnumerator() => ((IEnumerable<object>)values).GetEnumerator();

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Sequence_with_its_own_Contains_used_as_the_receiver_and_as_an_argument(bool allowNonUtc)
    {
        var collection = SeedEvents(allowNonUtc);
        using var db = Context(collection, allowNonUtc);
        var w = new WithOwnContains(B, B.AddDays(3));
        var objects = new ObjectsWithOwnContains(B, B.AddDays(3));

        Assert.Equal(["a", "c"], Names(db.Entities.Where(e => w.Contains(e.Date))));
        Assert.Equal(["a", "c"], Names(db.Entities.Where(e => w.Any(d => d == e.Date))));
        Assert.Equal(["a", "c"], Names(db.Entities.Where(e => w.Any(d => d == e.Date) || w.Contains(e.Date))));
        Assert.Equal(["a", "c"], Names(db.Entities.Where(e => w.Contains(e.Date) || w.Any(d => d == e.Date))));
        Assert.Equal(
            ["a", "c"],
            Names(db.Entities.Where(e => w.Contains(e.Date) || w.Any(d => d == e.Date) || w.Contains(e.Date) || w.Any(d => d == e.Date))));
        Assert.Equal(["a", "c"], Names(db.Entities.Where(e => objects.Contains((object)e.Date))));
    }

    [Fact]
    public void Sequence_with_its_own_Contains_holding_a_non_utc_DateTime_is_rejected_in_either_role()
    {
        var collection = SeedEvents();
        using var db = Context(collection, allowNonUtc: false);
        var w = new WithOwnContains(B, Local);
        var objects = new ObjectsWithOwnContains(B, Unspecified);

        AssertRejected(() => db.Entities.Where(e => w.Contains(e.Date)).ToList(), "Kind=Local");
        AssertRejected(() => db.Entities.Where(e => w.Any(d => d == e.Date) || w.Contains(e.Date)).ToList(), "Kind=Local");
        AssertRejected(() => db.Entities.Where(e => objects.Contains((object)e.Date)).ToList(), "Kind=Unspecified");
    }

    // A compiled query, and a cached one whose captured variable is assigned another sequence between executions: each
    // execution checks and sends the sequence it is given, once.

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Compiled_query_with_a_one_shot_sequence_parameter(bool allowNonUtc)
    {
        var collection = SeedEvents(allowNonUtc);
        using var db = Context(collection, allowNonUtc);
        var namesIn = EF.CompileQuery(
            (SingleEntityDbContext<Event> context, OneShotSequence dates)
                => context.Entities.Where(e => dates.Contains(e.Date)).Select(e => e.Name));

        var first = new OneShotSequence(B);
        Assert.Equal(["a"], namesIn(db, first).Order().ToArray());
        var second = new OneShotSequence(B.AddDays(3));
        Assert.Equal(["c"], namesIn(db, second).Order().ToArray());
        var third = new OneShotSequence(B, Local);
        if (allowNonUtc)
        {
            namesIn(db, third).ToList();
        }
        else
        {
            AssertRejected(() => namesIn(db, third).ToList(), "Kind=Local");
        }

        var fourth = new OneShotSequence(B, B.AddDays(1));
        Assert.Equal(["a", "b"], namesIn(db, fourth).Order().ToArray());
        Assert.Equal([1, 1, 1, 1], new[] {first.Passes, second.Passes, third.Passes, fourth.Passes});
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Cached_query_whose_captured_one_shot_sequence_is_reassigned(bool allowNonUtc)
    {
        var collection = SeedEvents(allowNonUtc);
        using var db = Context(collection, allowNonUtc);
        var dates = new OneShotSequence(B);
        var query = db.Entities.Where(e => dates.Contains(e.Date));

        var first = dates;
        Assert.Equal(["a"], Names(query));
        dates = new OneShotSequence(B.AddDays(3));
        Assert.Equal(["c"], Names(query));
        Assert.Equal([1, 1], new[] {first.Passes, dates.Passes});
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Contains_with_a_nullable_DateTime_list_or_array_holding_null(bool allowNonUtc)
    {
        var collection = SeedEvents(allowNonUtc);
        using var db = Context(collection, allowNonUtc);
        var list = new List<DateTime?> {B.AddDays(5), null};
        DateTime?[] array = [B.AddDays(3), null];

        Assert.Equal(["a", "b"], Names(db.Entities.Where(e => list.Contains(e.NDate))));
        Assert.Equal(["b", "c"], Names(db.Entities.Where(e => array.Contains(e.NDate))));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_collection_of_DateTime_values_is_sent_as_it_is(bool allowNonUtc)
    {
        var collection = SeedEvents(allowNonUtc);
        using var db = Context(collection, allowNonUtc);
        var set = new HashSet<DateTime> {B, B.AddDays(1)};
        var counting = new CountingCollection(B.AddDays(3));
        // Typed as a sequence, so that a list could stand for it: it is a collection all the same.
        IEnumerable<DateTime> countingSequence = new CountingCollection(B.AddDays(3));

        Assert.Equal(["a", "b"], Names(db.Entities.Where(e => set.Contains(e.Date))));
        Assert.Equal(["c"], Names(db.Entities.Where(e => counting.Contains(e.Date))));
        Assert.Equal(["c"], Names(db.Entities.Where(e => countingSequence.Contains(e.Date))));

        // The driver makes one pass over it; strict mode makes one more to check it, and does not copy it.
        Assert.Equal(allowNonUtc ? 1 : 2, counting.Passes);
        Assert.Equal(allowNonUtc ? 1 : 2, ((CountingCollection)countingSequence).Passes);
    }

    // The driver evaluates on the client the largest part of the query that reads nothing from the documents. When that
    // value is not a DateTime (DateTime.Now.Year, a TimeSpan difference, a bool), no DateTime is sent, so none is checked.

    private class Dated : BaseIdEntity
    {
        public string Name { get; set; } = "";
        public int Year { get; set; }
        public bool Flag { get; set; }
        public int Count { get; set; }
        public TimeSpan Span { get; set; }
        public DateTime Date { get; set; }
    }

    // Rows "a" and "b" hold the current local and Utc year, so a query comparing with either year finds them.
    private (IMongoCollection<Dated> Collection, Func<int, string[]> WithYear) SeedDated(
        object? variant = null, [CallerMemberName] string? name = null)
    {
        var collection = Database.CreateCollection<Dated>(name, variant);
        var localYear = DateTime.Now.Year;
        var utcYear = DateTime.UtcNow.Year;
        using var db = SingleEntityDbContext.Create(collection);
        db.Entities.Add(new Dated {Name = "a", Year = localYear, Flag = true, Count = 1, Span = TimeSpan.FromDays(1), Date = B});
        db.Entities.Add(new Dated {Name = "b", Year = utcYear, Flag = false, Count = 2, Span = TimeSpan.FromDays(2), Date = B.AddDays(1)});
        db.Entities.Add(new Dated {Name = "c", Year = 1999, Flag = true, Count = 3, Span = TimeSpan.Zero, Date = B.AddDays(3)});
        db.Entities.Add(new Dated {Name = "d", Year = 50000, Flag = false, Count = 4, Span = TimeSpan.FromDays(3), Date = B.AddDays(5)});
        db.SaveChanges();
        return (collection, year => new[] {("a", localYear), ("b", utcYear)}.Where(r => r.Item2 == year).Select(r => r.Item1).ToArray());
    }

    private static SingleEntityDbContext<Dated> DatedContext(IMongoCollection<Dated> collection, bool allowNonUtc)
        => SingleEntityDbContext.Create(collection, optionsBuilderAction: allowNonUtc ? AllowNonUtc(collection) : null);

    private static string[] Names(IQueryable<Dated> query)
        => query.Select(e => e.Name).AsEnumerable().Order().ToArray();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Where_int_compared_with_the_year_of_DateTime_Now(bool allowNonUtc)
    {
        var (collection, withYear) = SeedDated(allowNonUtc);
        using var db = DatedContext(collection, allowNonUtc);

        Assert.Equal(withYear(DateTime.Now.Year), Names(db.Entities.Where(e => e.Year == DateTime.Now.Year)));
        Assert.Equal(withYear(DateTime.UtcNow.Year), Names(db.Entities.Where(e => e.Year == DateTime.UtcNow.Year)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Where_DateTime_Now_compared_with_a_Utc_parameter(bool allowNonUtc)
    {
        var (collection, _) = SeedDated(allowNonUtc);
        using var db = DatedContext(collection, allowNonUtc);
        var utc = B;

        Assert.Equal(["a", "b", "c", "d"], Names(db.Entities.Where(e => DateTime.Now > utc)));
        Assert.Equal(["c", "d"], Names(db.Entities.Where(e => e.Count > 2 && DateTime.Now > utc)));
        Assert.Empty(Names(db.Entities.Where(e => DateTime.Now < utc)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Where_int_compared_with_the_days_since_a_new_DateTime(bool allowNonUtc)
    {
        var (collection, _) = SeedDated(allowNonUtc);
        using var db = DatedContext(collection, allowNonUtc);

        Assert.Equal(["a", "b", "c"], Names(db.Entities.Where(e => e.Year < (DateTime.UtcNow - new DateTime(2000, 1, 1)).Days)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Where_TimeSpan_bool_and_DateOnly_values_computed_from_DateTime_values(bool allowNonUtc)
    {
        var (collection, withYear) = SeedDated(allowNonUtc);
        using var db = DatedContext(collection, allowNonUtc);
        var utc = B;

        Assert.Equal(["c", "d"], Names(db.Entities.Where(e => e.Count > 2 && DateTime.Now - utc > TimeSpan.Zero)));
        Assert.Equal(
            ["a"],
            Names(db.Entities.Where(e => e.Span == new DateTime(DateTime.Now.Year, 1, 2) - new DateTime(DateTime.Now.Year, 1, 1))));
        Assert.Equal(["a", "c"], Names(db.Entities.Where(e => e.Flag == (DateTime.Now.Year > 2000))));
        Assert.Equal(withYear(DateTime.Now.Year), Names(db.Entities.Where(e => e.Year == DateOnly.FromDateTime(DateTime.Now).Year)));
    }

    // The value of the expression is what is checked, and it is not a DateTime: a Local or Unspecified value captured inside it
    // is evaluated by the driver and never sent, so it is accepted, with or without the opt-out.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Non_utc_value_captured_inside_a_non_DateTime_value_evaluated_by_the_driver_is_not_checked(bool allowNonUtc)
    {
        var (collection, _) = SeedDated(allowNonUtc);
        using var db = DatedContext(collection, allowNonUtc);
        var local = Local;
        var unspecified = Unspecified;

        Assert.Equal(["a", "b", "c", "d"], Names(db.Entities.Where(e => (DateTime.UtcNow - local).Days > -100000)));
        Assert.Equal(["a", "b", "c", "d"], Names(db.Entities.Where(e => (DateTime.UtcNow - unspecified).TotalDays > -100000)));
        Assert.Equal(["a", "b", "c", "d"], Names(db.Entities.Where(e => local.Year > 0)));
        Assert.Equal(["c", "d"], Names(db.Entities.Where(e => e.Count > 2 && local < DateTime.MaxValue)));
    }

    [Fact]
    public void DateTime_values_evaluated_by_the_driver_are_still_checked_next_to_non_DateTime_ones()
    {
        var (collection, _) = SeedDated();
        using var db = DatedContext(collection, allowNonUtc: false);

        AssertRejected(() => db.Entities.Where(e => e.Date > DateTime.Now).ToList(), "Dated.Date");
        AssertRejected(() => db.Entities.Where(e => e.Date == new DateTime(2020, 1, 1)).ToList(), "Kind=Unspecified");
        AssertRejected(() => db.Entities.Where(e => e.Date.AddDays(1) > DateTime.Now).ToList(), "Kind=Local");
        AssertRejected(() => db.Entities.Where(e => e.Date > DateTime.Now.AddDays(-1)).ToList(), "Kind=Local");
        AssertRejected(() => db.Entities.Where(e => e.Year == DateTime.Now.Year && e.Date > DateTime.Now).ToList(), "Kind=Local");
        AssertRejected(() => db.Entities.Select(e => new {Now = DateTime.Now}).ToList(), "Kind=Local");

        // A bool that references nothing from the documents is still checked inside when it contains a lambda.
        var dates = new List<DateTime> {B};
        AssertRejected(() => db.Entities.Where(e => dates.Any(d => d > DateTime.Now)).ToList(), "Kind=Local");
    }

    // A DateTime value that the driver evaluates is evaluated once per execution, here, and sent as a constant; so code in it
    // runs once, and the value checked is the value sent.

    private static int _stampCalls;

    private static DateTime Stamp(DateTime value)
    {
        Interlocked.Increment(ref _stampCalls);
        return value.ToUniversalTime();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Code_in_a_DateTime_value_evaluated_by_the_driver_runs_once_per_execution(bool allowNonUtc)
    {
        var (collection, _) = SeedDated(allowNonUtc);
        using var db = DatedContext(collection, allowNonUtc);
        // A delegate, so that the call is an Invoke on a captured value. (Before EF-491 treated only the driver and provider
        // assemblies as not client-evaluable, a method in a MongoDB.* namespace such as Stamp was wrongly not evaluated.)
        Func<DateTime, DateTime> stamp = Stamp;
        var query = db.Entities.Where(e => e.Date < stamp(DateTime.Now));

        for (var execution = 0; execution < 2; execution++)
        {
            var before = _stampCalls;
            Assert.Equal(["a", "b", "c", "d"], Names(query));
            Assert.Equal(1, _stampCalls - before);
        }
    }

    // A helper declared in a MongoDB.* namespace (this project's) is evaluated by the driver on the client like any other
    // method; only the driver's own helper classes and the provider's assembly are not.

    private static DateTime ToUtc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);

    private static DateTime Unchanged(DateTime value) => value;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Where_compared_with_a_helper_in_a_MongoDB_namespace_that_returns_a_Utc_value(bool allowNonUtc)
    {
        var (collection, _) = SeedDated(allowNonUtc);
        using var db = DatedContext(collection, allowNonUtc);

        Assert.Equal(["a", "b", "c", "d"], Names(db.Entities.Where(e => e.Date < ToUtc(DateTime.Now))));
        Assert.Equal(["a", "b"], Names(db.Entities.Where(e => e.Date < ToUtc(new DateTime(2020, 1, 3)))));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Where_compared_with_a_helper_in_a_MongoDB_namespace_that_returns_a_non_Utc_value(bool allowNonUtc)
    {
        var (collection, _) = SeedDated(allowNonUtc);
        using var db = DatedContext(collection, allowNonUtc);

        if (allowNonUtc)
        {
            Assert.Equal(["a", "b", "c", "d"], Names(db.Entities.Where(e => e.Date < Unchanged(DateTime.Now))));
        }
        else
        {
            AssertRejected(() => db.Entities.Where(e => e.Date < Unchanged(DateTime.Now)).ToList(), "Kind=Local");
        }
    }

    // A long chain of conditions: deciding which parts the driver evaluates must not cost more for each condition added. 150
    // terms, because a much deeper tree (about 270 terms here) overflows the stack of the translation, whatever the options.

    private static Expression<Func<Dated, bool>> CountChain(int terms, Expression<Func<DateTime>> after)
    {
        var e = Expression.Parameter(typeof(Dated), "e");
        Expression? body = null;
        for (var count = 0; count < terms; count++)
        {
            var term = Expression.AndAlso(
                Expression.Equal(Expression.Property(e, nameof(Dated.Count)), Expression.Constant(count)),
                Expression.GreaterThan(Expression.Property(e, nameof(Dated.Date)), after.Body));
            body = body == null ? term : Expression.OrElse(body, term);
        }

        return Expression.Lambda<Func<Dated, bool>>(body!, e);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Long_chain_of_conditions_with_a_DateTime_value_translates(bool allowNonUtc)
    {
        var (collection, _) = SeedDated(allowNonUtc);
        using var db = DatedContext(collection, allowNonUtc);
        var after = B.AddDays(2);

        Assert.Equal(["c", "d"], Names(db.Entities.Where(CountChain(150, () => after))));
    }

    [Fact]
    public void Long_chain_of_conditions_with_a_Local_value_is_rejected()
    {
        var (collection, _) = SeedDated();
        using var db = DatedContext(collection, allowNonUtc: false);
        var after = DateTime.SpecifyKind(B.AddDays(2), DateTimeKind.Local);

        AssertRejected(() => db.Entities.Where(CountChain(150, () => after)).ToList(), "Dated.Date");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Value_computed_from_the_row_is_not_evaluated_by_the_driver(bool allowNonUtc)
    {
        var (collection, _) = SeedDated(allowNonUtc);
        using var db = DatedContext(collection, allowNonUtc);
        var utc = B.AddDays(4);

        Assert.Equal(["c", "d"], Names(db.Entities.Where(e => e.Date.AddDays(e.Count) > utc)));
        Assert.Equal(["d"], Names(db.Entities.Where(e => e.Year > DateTime.Now.Year + e.Count)));
    }

    // A Local-kind property keeps accepting Local values in queries where the value is compared directly with it.

    private class LocalEvent : BaseIdEntity
    {
        public string Name { get; set; } = "";
        public int Count { get; set; }
        public DateTime LocalDate { get; set; }
        public DateTime? NLocalDate { get; set; }
        public DateTime Date { get; set; }
    }

    private static void ConfigureLocalEvent(ModelBuilder mb)
        => mb.Entity<LocalEvent>(b =>
        {
            b.Property(e => e.LocalDate).HasDateTimeKind(DateTimeKind.Local);
            b.Property(e => e.NLocalDate).HasDateTimeKind(DateTimeKind.Local);
        });

    private IMongoCollection<LocalEvent> SeedLocalEvents(object? variant = null, [CallerMemberName] string? name = null)
    {
        var collection = Database.CreateCollection<LocalEvent>(name, variant);
        using var db = SingleEntityDbContext.Create(collection, ConfigureLocalEvent);
        db.Entities.Add(new LocalEvent {Name = "a", Count = 1, LocalDate = Local, NLocalDate = Local, Date = Utc});
        db.Entities.Add(new LocalEvent {Name = "b", Count = 2, LocalDate = Local.AddDays(1), NLocalDate = null, Date = Utc.AddDays(1)});
        db.SaveChanges();
        return collection;
    }

    private static SingleEntityDbContext<LocalEvent> LocalContext(IMongoCollection<LocalEvent> collection, bool allowNonUtc)
        => SingleEntityDbContext.Create(
            collection, ConfigureLocalEvent, optionsBuilderAction: allowNonUtc ? AllowNonUtc(collection) : null);

    private static string[] Names(IQueryable<LocalEvent> query)
        => query.Select(e => e.Name).AsEnumerable().Order().ToArray();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Local_kind_property_compared_with_a_Local_value_is_accepted(bool allowNonUtc)
    {
        var collection = SeedLocalEvents(allowNonUtc);
        using var db = LocalContext(collection, allowNonUtc);
        var local = Local;
        DateTime? nullableLocal = Local;

        Assert.Equal(["a"], Names(db.Entities.Where(e => e.LocalDate == local)));
        Assert.Equal(["a"], Names(db.Entities.Where(e => local == e.LocalDate)));
        Assert.Equal(["b"], Names(db.Entities.Where(e => e.LocalDate > local)));
        Assert.Equal(["a", "b"], Names(db.Entities.Where(e => e.LocalDate >= local)));
        Assert.Equal(["b"], Names(db.Entities.Where(e => e.LocalDate != local)));
        Assert.Equal(["a"], Names(db.Entities.Where(e => EF.Property<DateTime>(e, nameof(LocalEvent.LocalDate)) <= local)));
        Assert.Equal(["a"], Names(db.Entities.Where(e => e.NLocalDate == nullableLocal)));
        Assert.Equal(["a"], Names(db.Entities.Where(e => e.LocalDate == new DateTime(2008, 10, 24, 12, 0, 0, DateTimeKind.Local))));
        Assert.Equal([false, true], db.Entities.OrderBy(e => e.Count).Select(e => e.LocalDate > local).ToArray());
        Assert.Equal(["a"], Names(db.Entities.Where(e => e.LocalDate == EF.Constant(local))));

        // Equals and Contains compare with the property's serializer too.
        var locals = new List<DateTime> {Local};
        Assert.Equal(["a"], Names(db.Entities.Where(e => e.LocalDate.Equals(local))));
        Assert.Equal(["a"], Names(db.Entities.Where(e => locals.Contains(e.LocalDate))));

        // DateTime.Now is left in the query by EF Core and evaluated by the driver; it is Local, like the values written.
        Assert.Equal(["a", "b"], Names(db.Entities.Where(e => e.LocalDate < DateTime.Now)));
        Assert.Equal(["a"], Names(db.Entities.Where(e => e.LocalDate < DateTime.Now.AddYears(-10) && e.Count == 1)));
    }

    [Theory]
    [InlineData(DateTimeKind.Unspecified)]
    [InlineData(DateTimeKind.Local)]
    public void Constants_inlined_with_EF_Constant_are_validated(DateTimeKind kind)
    {
        var collection = SeedLocalEvents(kind);
        using var db = LocalContext(collection, allowNonUtc: false);
        var value = DateTime.SpecifyKind(Utc, kind);
        var values = new List<DateTime> {Utc, value};
        var utc = Utc;

        AssertRejected(() => db.Entities.Where(e => e.Date == EF.Constant(value)).ToList(), "LocalEvent.Date");
        AssertRejected(() => db.Entities.Where(e => EF.Constant(values).Contains(e.Date)).ToList(), $"Kind={kind}");
        AssertRejected(() => db.Entities.Where(e => e.Date.AddDays(1) > EF.Constant(value)).ToList(), $"Kind={kind}");

        Assert.Equal(["a"], Names(db.Entities.Where(e => e.Date == EF.Constant(utc))));
    }

    [Fact]
    public void Values_evaluated_by_the_driver_are_validated_as_a_whole()
    {
        var collection = SeedLocalEvents();
        using var db = LocalContext(collection, allowNonUtc: false);

        AssertRejected(() => db.Entities.Where(e => e.Date < DateTime.Now).ToList(), "LocalEvent.Date");
        AssertRejected(() => db.Entities.Where(e => e.Date < new DateTime(2030, 1, 1)).ToList(), "Kind=Unspecified");
        AssertRejected(() => db.Entities.Where(e => e.Date.AddDays(1) < DateTime.Today).ToList(), "Kind=Local");

        // Only the value the driver evaluates counts, not its parts.
        Assert.Equal(["a", "b"], Names(db.Entities.Where(e => e.Date < DateTime.Now.ToUniversalTime())));
        Assert.Equal(["a", "b"], Names(db.Entities.Where(e => e.Date < DateTime.UtcNow)));
        Assert.Equal(
            ["a", "b"],
            Names(db.Entities.Where(e => e.Date < DateTime.SpecifyKind(new DateTime(2030, 1, 1), DateTimeKind.Utc))));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_list_of_objects_gets_no_Local_exemption_from_a_Local_kind_property(bool allowNonUtc)
    {
        var collection = SeedLocalEvents(allowNonUtc);
        using var db = LocalContext(collection, allowNonUtc);
        object[] locals = [Local];

        if (allowNonUtc)
        {
            Assert.Equal(["a"], Names(db.Entities.Where(e => locals.Contains((object)e.LocalDate))));
        }
        else
        {
            AssertRejected(() => db.Entities.Where(e => locals.Contains((object)e.LocalDate)).ToList(), "Cannot write DateTime with Kind=Local;");
        }
    }

    [Fact]
    public void Local_kind_property_compared_with_an_Unspecified_value_is_rejected()
    {
        var collection = SeedLocalEvents();
        using var db = LocalContext(collection, allowNonUtc: false);
        var unspecified = Unspecified;

        AssertRejected(() => db.Entities.Where(e => e.LocalDate == unspecified).ToList(), "LocalEvent.LocalDate");
        AssertRejected(() => db.Entities.Where(e => unspecified < e.LocalDate).ToList(), "Kind=Unspecified");
    }

    [Fact]
    public void Local_value_is_rejected_everywhere_but_a_direct_comparison_with_a_Local_kind_property()
    {
        var collection = SeedLocalEvents();
        using var db = LocalContext(collection, allowNonUtc: false);
        var local = Local;
        var locals = new List<DateTime> {Local};

        // Compared with a property that is not Local-kind: the message names the property.
        AssertRejected(() => db.Entities.Where(e => e.Date == local).ToList(), "LocalEvent.Date");
        AssertRejected(() => db.Entities.Where(e => local > e.Date).ToList(), "Kind=Local");
        // A lambda parameter named like a query parameter (EF Core 8 and 9 name those "__...") is still a lambda parameter, so
        // the comparison in it is not one the driver evaluates without the documents.
        var utcs = new List<DateTime> {Utc};
        AssertRejected(() => db.Entities.Where(e => utcs.Any(__d => __d > local)).ToList(), "Kind=Local");

        // Next to a computed value, as the receiver of a method, or in a projection, conditional, coalesce or list.
        AssertRejected(() => db.Entities.Where(e => e.LocalDate.AddDays(1) > local).ToList(), "Kind=Local");
        AssertRejected(() => db.Entities.Where(e => local.AddDays(e.Count) == e.LocalDate).ToList(), "Kind=Local");
        AssertRejected(() => db.Entities.Select(e => e.Date > local).ToList(), "LocalEvent.Date");
        AssertRejected(() => db.Entities.Select(e => e.LocalDate.AddDays(1) > local).ToList(), "Kind=Local");
        AssertRejected(() => db.Entities.Select(e => e.Count > 1 ? local : e.LocalDate).ToList(), "Kind=Local");
        AssertRejected(() => db.Entities.Select(e => e.NLocalDate ?? local).ToList(), "Kind=Local");

        // Equals and Contains compare with the property like == does, so a property that is not Local-kind rejects Local.
        AssertRejected(() => db.Entities.Where(e => e.Date.Equals(local)).ToList(), "LocalEvent.Date");
        AssertRejected(() => db.Entities.Where(e => locals.Contains(e.Date)).ToList(), "LocalEvent.Date");
    }

    [Fact]
    public void Opt_out_accepts_non_utc_values_in_every_position()
    {
        var collection = SeedLocalEvents();
        using var lenient = LocalContext(collection, allowNonUtc: true);
        using var strict = LocalContext(collection, allowNonUtc: false);
        var local = Local;
        var localAsUtc = Local.ToUniversalTime();
        var unspecified = Unspecified;
        // The driver converts an Unspecified value as if it were Local.
        var unspecifiedAsLocal = DateTime.SpecifyKind(Unspecified, DateTimeKind.Local);
        var locals = new List<DateTime> {Local};

        Assert.Equal(["a"], Names(lenient.Entities.Where(e => locals.Contains(e.LocalDate))));
        Assert.Equal(Names(strict.Entities.Where(e => e.Date == localAsUtc)), Names(lenient.Entities.Where(e => e.Date == local)));
        Assert.Equal(
            Names(strict.Entities.Where(e => e.LocalDate.AddDays(1) > localAsUtc)),
            Names(lenient.Entities.Where(e => e.LocalDate.AddDays(1) > local)));
        Assert.Equal(
            Names(strict.Entities.Where(e => e.LocalDate == unspecifiedAsLocal)),
            Names(lenient.Entities.Where(e => e.LocalDate == unspecified)));
        // Row "a" (Count 1) yields its stored LocalDate, which is Local; row "b" yields the Local value.
        Assert.Equal(
            [localAsUtc, localAsUtc],
            lenient.Entities.OrderBy(e => e.Count).Select(e => e.Count > 1 ? local : e.LocalDate).AsEnumerable()
                .Select(d => d.ToUniversalTime()).ToArray());
        Assert.Equal(2, lenient.Entities.Select(e => e.NLocalDate ?? local).ToList().Count);
    }

    // The same for a property of an owned entity.

    private class OwnedLocalEvent : BaseIdEntity
    {
        public string Name { get; set; } = "";
        public LocalSlot Owned { get; set; } = new();
    }

    private class LocalSlot
    {
        public DateTime LocalWhen { get; set; }
        public DateTime When { get; set; }
    }

    private static void ConfigureOwnedLocalEvent(ModelBuilder mb)
        => mb.Entity<OwnedLocalEvent>().OwnsOne(e => e.Owned, o => o.Property(s => s.LocalWhen).HasDateTimeKind(DateTimeKind.Local));

    private IMongoCollection<OwnedLocalEvent> SeedOwnedLocalEvents(object? variant = null, [CallerMemberName] string? name = null)
    {
        var collection = Database.CreateCollection<OwnedLocalEvent>(name, variant);
        using var db = SingleEntityDbContext.Create(collection, ConfigureOwnedLocalEvent);
        db.Entities.Add(new OwnedLocalEvent {Name = "a", Owned = new LocalSlot {LocalWhen = Local, When = Utc}});
        db.Entities.Add(new OwnedLocalEvent {Name = "b", Owned = new LocalSlot {LocalWhen = Local.AddDays(1), When = Utc.AddDays(1)}});
        db.SaveChanges();
        return collection;
    }

    private static SingleEntityDbContext<OwnedLocalEvent> OwnedLocalContext(
        IMongoCollection<OwnedLocalEvent> collection, bool allowNonUtc)
        => SingleEntityDbContext.Create(
            collection, ConfigureOwnedLocalEvent, optionsBuilderAction: allowNonUtc ? AllowNonUtc(collection) : null);

    private static string[] Names(IQueryable<OwnedLocalEvent> query)
        => query.Select(e => e.Name).AsEnumerable().Order().ToArray();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Owned_Local_kind_property_compared_with_a_Local_value_is_accepted(bool allowNonUtc)
    {
        var collection = SeedOwnedLocalEvents(allowNonUtc);
        using var db = OwnedLocalContext(collection, allowNonUtc);
        var local = Local;

        Assert.Equal(["a"], Names(db.Entities.Where(e => e.Owned.LocalWhen == local)));
        Assert.Equal(["b"], Names(db.Entities.Where(e => e.Owned.LocalWhen > local)));
        Assert.Equal(["a"], Names(db.Entities.Where(e => e.Owned.LocalWhen.Equals(local))));
    }

    [Fact]
    public void Owned_Local_kind_property_rejects_Unspecified_and_an_owned_property_that_is_not_Local_kind_rejects_Local()
    {
        var collection = SeedOwnedLocalEvents();
        using var db = OwnedLocalContext(collection, allowNonUtc: false);
        var unspecified = Unspecified;
        var local = Local;

        AssertRejected(() => db.Entities.Where(e => e.Owned.LocalWhen == unspecified).ToList(), "LocalSlot.LocalWhen");
        AssertRejected(() => db.Entities.Where(e => e.Owned.LocalWhen > unspecified).ToList(), "Kind=Unspecified");
        AssertRejected(() => db.Entities.Where(e => e.Owned.When == local).ToList(), "LocalSlot.When");
        AssertRejected(() => db.Entities.Where(e => e.Owned.When.Equals(local)).ToList(), "Kind=Local");
    }

    [Fact]
    public void Opt_out_accepts_non_utc_values_compared_with_owned_properties()
    {
        var collection = SeedOwnedLocalEvents();
        using var lenient = OwnedLocalContext(collection, allowNonUtc: true);
        using var strict = OwnedLocalContext(collection, allowNonUtc: false);
        var local = Local;
        var localAsUtc = Local.ToUniversalTime();
        var unspecified = Unspecified;
        // The driver converts an Unspecified value as if it were Local.
        var unspecifiedAsLocal = DateTime.SpecifyKind(Unspecified, DateTimeKind.Local);

        Assert.Equal(
            Names(strict.Entities.Where(e => e.Owned.LocalWhen == unspecifiedAsLocal)),
            Names(lenient.Entities.Where(e => e.Owned.LocalWhen == unspecified)));
        Assert.Equal(Names(strict.Entities.Where(e => e.Owned.When == localAsUtc)), Names(lenient.Entities.Where(e => e.Owned.When == local)));
    }

    // One CLR type owned in two places, configured differently: the value's treatment (the Local exemption and the property
    // named in the message) must come from the ownership the query goes through, not from the first owned entity type found
    // with that CLR type.

    private class Item : BaseIdEntity
    {
        public string Name { get; set; } = "";
        public SharedSlot Owned { get; set; } = new();
        public List<SharedSlot> Slots { get; set; } = [];
        public List<SharedSlot> Others { get; set; } = [];
    }

    private class SharedSlot
    {
        public DateTime When { get; set; }
    }

    // localSlots: Slots.When is Local-kind and Owned.When and Others.When are not; otherwise the other way round. ownsManyFirst:
    // the order in which the ownerships are configured.
    private static Action<ModelBuilder> ConfigureItem(bool localSlots, bool ownsManyFirst)
        => mb => mb.Entity<Item>(b =>
        {
            if (ownsManyFirst)
            {
                OwnsSlots();
            }

            b.OwnsOne(i => i.Owned, o =>
            {
                if (!localSlots)
                {
                    o.Property(s => s.When).HasDateTimeKind(DateTimeKind.Local);
                }
            });

            if (!ownsManyFirst)
            {
                OwnsSlots();
            }

            b.OwnsMany(i => i.Others, o =>
            {
                if (!localSlots)
                {
                    o.Property(s => s.When).HasDateTimeKind(DateTimeKind.Local);
                }
            });

            void OwnsSlots()
                => b.OwnsMany(i => i.Slots, o =>
                {
                    if (localSlots)
                    {
                        o.Property(s => s.When).HasDateTimeKind(DateTimeKind.Local);
                    }
                });
        });

    // Row "a" holds the base value and row "b" a day later, in every ownership: Local values for the Local-kind ones, Utc for
    // the others.
    private IMongoCollection<Item> SeedItems(bool localSlots, bool ownsManyFirst, object? variant, [CallerMemberName] string? name = null)
    {
        var collection = Database.CreateCollection<Item>(name, [localSlots, ownsManyFirst, variant]);
        using var db = SingleEntityDbContext.Create(collection, ConfigureItem(localSlots, ownsManyFirst));
        Add("a", 0);
        Add("b", 1);
        db.SaveChanges();
        return collection;

        void Add(string n, int days)
        {
            var owned = (localSlots ? Utc : Local).AddDays(days);
            var slot = (localSlots ? Local : Utc).AddDays(days);
            db.Entities.Add(
                new Item
                {
                    Name = n, Owned = new SharedSlot {When = owned}, Slots = [new SharedSlot {When = slot}],
                    Others = [new SharedSlot {When = owned}]
                });
        }
    }

    private static SingleEntityDbContext<Item> ItemContext(
        IMongoCollection<Item> collection, bool localSlots, bool ownsManyFirst, bool allowNonUtc)
        => SingleEntityDbContext.Create(
            collection, ConfigureItem(localSlots, ownsManyFirst), optionsBuilderAction: allowNonUtc ? AllowNonUtc(collection) : null);

    private static string[] Names(IQueryable<Item> query)
        => query.Select(e => e.Name).AsEnumerable().Order().ToArray();

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Shared_owned_type_takes_the_Local_exemption_from_the_ownership_the_query_navigates(bool localSlots, bool ownsManyFirst)
    {
        var collection = SeedItems(localSlots, ownsManyFirst, variant: null);
        using var db = ItemContext(collection, localSlots, ownsManyFirst, allowNonUtc: false);
        var local = Local;
        var locals = new List<DateTime> {Local};
        var localSlot = new SharedSlot {When = Local};

        if (localSlots)
        {
            Assert.Equal(["b"], Names(db.Entities.Where(i => i.Slots.Any(s => s.When > local))));
            Assert.Equal(["a", "b"], Names(db.Entities.Where(i => i.Slots.Any(s => s.When < DateTime.Now))));
            Assert.Equal(["a"], Names(db.Entities.Where(i => i.Slots.Select(s => s.When).Contains(local))));
            Assert.Equal(["a"], Names(db.Entities.Where(i => i.Slots.Any(s => locals.Contains(s.When)))));
            Assert.Equal(["a"], Names(db.Entities.Where(i => i.Slots.Contains(localSlot))));
            AssertRejected(() => db.Entities.Where(i => i.Owned.When == local).ToList(), "'Item.Owned#SharedSlot.When'");
            AssertRejected(() => db.Entities.Where(i => i.Owned.When < DateTime.Now).ToList(), "'Item.Owned#SharedSlot.When'");
        }
        else
        {
            const string slots = "'Item.Slots#SharedSlot.When'";
            AssertRejected(() => db.Entities.Where(i => i.Slots.Any(s => s.When > local)).ToList(), slots);
            AssertRejected(() => db.Entities.Where(i => i.Slots.Any(s => s.When < DateTime.Now)).ToList(), slots);
            AssertRejected(() => db.Entities.Where(i => i.Slots.Select(s => s.When).Contains(local)).ToList(), slots);
            AssertRejected(() => db.Entities.Where(i => i.Slots.Any(s => locals.Contains(s.When))).ToList(), slots);
            AssertRejected(() => db.Entities.Where(i => i.Slots.Contains(localSlot)).ToList(), slots);
            Assert.Equal(["a"], Names(db.Entities.Where(i => i.Owned.When == local)));
            Assert.Equal(["a", "b"], Names(db.Entities.Where(i => i.Owned.When < DateTime.Now)));
        }

        // Utc values are accepted for both ownerships, whatever their kind configuration.
        var ownedUtc = localSlots ? Utc : Local.ToUniversalTime();
        var slotUtc = localSlots ? Local.ToUniversalTime() : Utc;
        Assert.Equal(["a"], Names(db.Entities.Where(i => i.Owned.When == ownedUtc)));
        Assert.Equal(["b"], Names(db.Entities.Where(i => i.Slots.Any(s => s.When > slotUtc))));

        // Where the provider cannot tell which ownership the value is compared with (a sequence built from two ownerships
        // configured differently, or an element taken out of a collection), a Local value is rejected and no property is named.
        const string unnamed = "Cannot write DateTime with Kind=Local;";
        AssertRejected(() => db.Entities.Where(i => i.Slots.Concat(i.Others).Any(s => s.When == local)).ToList(), unnamed);
        AssertRejected(() => db.Entities.Where(i => i.Others.Concat(i.Slots).Any(s => s.When == local)).ToList(), unnamed);
        AssertRejected(() => db.Entities.Where(i => i.Slots.Union(i.Others).Any(s => s.When == local)).ToList(), unnamed);
        AssertRejected(() => db.Entities.Where(i => i.Others.Union(i.Slots).Any(s => s.When == local)).ToList(), unnamed);
        AssertRejected(() => db.Entities.Where(i => i.Slots.Intersect(i.Others).Any(s => s.When == local)).ToList(), unnamed);
        AssertRejected(() => db.Entities.Where(i => i.Others.Intersect(i.Slots).Any(s => s.When == local)).ToList(), unnamed);
        AssertRejected(() => db.Entities.Where(i => i.Slots.Except(i.Others).Any(s => s.When == local)).ToList(), unnamed);
        AssertRejected(() => db.Entities.Where(i => i.Others.Except(i.Slots).Any(s => s.When == local)).ToList(), unnamed);
        AssertRejected(() => db.Entities.Where(i => i.Slots[0].When == local).ToList(), unnamed);
        AssertRejected(() => db.Entities.Where(i => i.Slots.First().When == local).ToList(), unnamed);
        Assert.Equal(["a"], Names(db.Entities.Where(i => i.Slots[0].When == slotUtc)));
        Assert.Equal(["a"], Names(db.Entities.Where(i => i.Slots.Concat(i.Others).Any(s => s.When == slotUtc))));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Opt_out_accepts_Local_values_compared_with_either_ownership_of_a_shared_owned_type(bool localSlots)
    {
        var collection = SeedItems(localSlots, ownsManyFirst: false, variant: "opt-out");
        using var lenient = ItemContext(collection, localSlots, ownsManyFirst: false, allowNonUtc: true);
        using var strict = ItemContext(collection, localSlots, ownsManyFirst: false, allowNonUtc: false);
        var local = Local;
        var localAsUtc = Local.ToUniversalTime();

        Assert.Equal(
            Names(strict.Entities.Where(i => i.Slots.Any(s => s.When > localAsUtc))),
            Names(lenient.Entities.Where(i => i.Slots.Any(s => s.When > local))));
        Assert.Equal(
            Names(strict.Entities.Where(i => i.Owned.When == localAsUtc)),
            Names(lenient.Entities.Where(i => i.Owned.When == local)));
        Assert.Equal(["a", "b"], Names(lenient.Entities.Where(i => i.Slots.Any(s => s.When < DateTime.Now))));
    }

    // The owned-instance Contains is rewritten into an Any over the collection; with the opt-out its MQL is the same as before
    // EF-491, and with the default options too.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Contains_of_an_owned_instance_renders_the_same_MQL_as_before(bool allowNonUtc)
    {
        var collection = SeedItems(localSlots: false, ownsManyFirst: false, variant: allowNonUtc);
        var (loggerFactory, spy) = SpyLoggerProvider.Create();
        using var db = SingleEntityDbContext.Create(
            collection, loggerFactory, ConfigureItem(localSlots: false, ownsManyFirst: false),
            optionsBuilderAction: allowNonUtc ? AllowNonUtc(collection) : null, sensitiveDataLogging: true);
        var slot = new SharedSlot {When = Utc};

        Assert.Equal(["a"], db.Entities.Where(i => i.Slots.Contains(slot)).Select(i => i.Name).ToArray());
        Assert.Contains(
            "{ \"$anyElementTrue\" : { \"$map\" : { \"input\" : \"$Slots\", \"as\" : \"v__0\", \"in\" : { \"$eq\" : [\"$$v__0.When\", ",
            spy.GetLogMessageByEventId(MongoEventId.ExecutedMqlQuery));
    }

    // On EF Core 8 and 9 a compiled query's parameter is named "__" and its own name, and the owned-instance Contains rewrite
    // names its lambda parameter too: the rewrite must not take a name a query parameter can have ("__x" for a parameter
    // declared as x), or the lambda parameter is replaced by that parameter's value.
    [Fact]
    public void Contains_of_an_owned_instance_in_a_compiled_query_whose_parameter_is_named_like_the_rewrite_lambda_parameter()
    {
        var collection = SeedItems(localSlots: false, ownsManyFirst: false, variant: null);
        using var db = ItemContext(collection, localSlots: false, ownsManyFirst: false, allowNonUtc: false);
        var namesWith = EF.CompileQuery(
            (SingleEntityDbContext<Item> context, SharedSlot x)
                => context.Entities.Where(i => i.Slots.Contains(x)).Select(i => i.Name));
        var namesWithUnderscores = EF.CompileQuery(
            (SingleEntityDbContext<Item> context, SharedSlot __x)
                => context.Entities.Where(i => i.Slots.Contains(__x)).Select(i => i.Name));

        Assert.Equal(["a"], namesWith(db, new SharedSlot {When = Utc}).ToArray());
        Assert.Equal(["a"], namesWithUnderscores(db, new SharedSlot {When = Utc}).ToArray());
        AssertRejected(() => namesWith(db, new SharedSlot {When = Local}).ToList(), "'Item.Slots#SharedSlot.When'");
        AssertRejected(() => namesWithUnderscores(db, new SharedSlot {When = Local}).ToList(), "'Item.Slots#SharedSlot.When'");
    }

    // A sequence that is not a collection and is in the tree as a constant (built with the Expression API; a captured variable is
    // a query parameter or a member of a closure constant instead). EF Core enumerates it once itself. Strict mode checks it
    // and sends the list it was enumerated into, so that the driver does not enumerate it again: the one-shot sequence of a
    // constant is spent by EF Core before the provider sees it, so what is counted is the passes, which with the opt-out are
    // EF Core's and the driver's, and in strict mode EF Core's and the check's.
    private sealed class CountingSequence(params DateTime[] values) : IEnumerable<DateTime>
    {
        public int Passes { get; private set; }

        public IEnumerator<DateTime> GetEnumerator()
        {
            Passes++;
            return ((IEnumerable<DateTime>)values).GetEnumerator();
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private static IQueryable<Event> ContainsConstantSequence(SingleEntityDbContext<Event> db, IEnumerable<DateTime> sequence)
    {
        var e = Expression.Parameter(typeof(Event), "e");
        var contains = Expression.Call(
            typeof(Enumerable), nameof(Enumerable.Contains), [typeof(DateTime)],
            Expression.Constant(sequence, typeof(IEnumerable<DateTime>)), Expression.Property(e, nameof(Event.Date)));
        return db.Entities.Where(Expression.Lambda<Func<Event, bool>>(contains, e));
    }

    [Fact]
    public void Contains_with_a_sequence_held_in_a_constant_expression_is_not_enumerated_again_by_the_driver_in_strict_mode()
    {
        var collection = SeedEvents();
        using var strict = Context(collection, allowNonUtc: false);
        using var lenient = Context(collection, allowNonUtc: true);

        var strictSequence = new CountingSequence(B, B.AddDays(3));
        var lenientSequence = new CountingSequence(B, B.AddDays(3));
        Assert.Equal(["a", "c"], Names(ContainsConstantSequence(strict, strictSequence)));
        Assert.Equal(["a", "c"], Names(ContainsConstantSequence(lenient, lenientSequence)));
        Assert.Equal(lenientSequence.Passes, strictSequence.Passes);

        AssertRejected(
            () => ContainsConstantSequence(strict, new CountingSequence(B, Local)).ToList(), "Event.Date");
    }

    private class ConvertedEvent : BaseIdEntity
    {
        public string Name { get; set; } = "";
        public DateTime When { get; set; }
    }

    [Fact]
    public void Value_compared_with_a_converted_property_is_checked_after_conversion_when_the_provider_type_is_DateTime()
    {
        var collection = Database.CreateCollection<ConvertedEvent>();
        // A converter that produces Unspecified values: writes and query values are both checked after conversion.
        static void Configure(ModelBuilder mb)
            => mb.Entity<ConvertedEvent>().Property(e => e.When)
                .HasConversion(v => DateTime.SpecifyKind(v, DateTimeKind.Unspecified), v => DateTime.SpecifyKind(v, DateTimeKind.Utc));

        using (var seed = SingleEntityDbContext.Create(collection, optionsBuilderAction: AllowNonUtc(collection)))
        {
            seed.Entities.Add(new ConvertedEvent {Name = "a", When = Utc});
            seed.SaveChanges();
        }

        using var db = SingleEntityDbContext.Create(collection, Configure);
        var utc = Utc;
        AssertRejected(() => db.Entities.Where(e => e.When == utc).ToList(), "ConvertedEvent.When");
    }

    [Fact]
    public void Value_compared_with_a_property_converted_to_a_non_DateTime_is_not_checked()
    {
        var collection = Database.CreateCollection<ConvertedEvent>();
        static void Configure(ModelBuilder mb)
            => mb.Entity<ConvertedEvent>().Property(e => e.When)
                .HasConversion(v => v.ToString("yyyy-MM-ddTHH:mm:ss"), v => DateTime.Parse(v, CultureInfo.InvariantCulture));

        using (var seed = SingleEntityDbContext.Create(collection, Configure))
        {
            seed.Entities.Add(new ConvertedEvent {Name = "a", When = Unspecified});
            seed.SaveChanges();
        }

        // Stored as a string, so the kind cannot matter, as for the write above.
        using var db = SingleEntityDbContext.Create(collection, Configure);
        var unspecified = Unspecified;
        Assert.Equal("a", db.Entities.Where(e => e.When == unspecified).Select(e => e.Name).Single());
    }

    private class ConvertedToDateTimeEvent : BaseIdEntity
    {
        public string Name { get; set; } = "";
        public DateTimeOffset Offset { get; set; }
        public string Text { get; set; } = "";
    }

    // Both converters produce Unspecified DateTime values.
    private static void ConfigureConvertedToDateTimeEvent(ModelBuilder mb)
        => mb.Entity<ConvertedToDateTimeEvent>(b =>
        {
            b.Property(e => e.Offset).HasConversion(v => v.DateTime, v => new DateTimeOffset(v.Ticks, TimeSpan.Zero));
            b.Property(e => e.Text).HasConversion(
                v => DateTime.Parse(v, CultureInfo.InvariantCulture),
                v => v.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture));
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Value_compared_with_a_non_DateTime_property_converted_to_DateTime_is_not_checked(bool allowNonUtc)
    {
        var collection = Database.CreateCollection<ConvertedToDateTimeEvent>(
            nameof(Value_compared_with_a_non_DateTime_property_converted_to_DateTime_is_not_checked), allowNonUtc);
        var offset = new DateTimeOffset(2008, 10, 24, 12, 0, 0, TimeSpan.Zero);
        const string text = "2008-10-24T12:00:00";

        // Writes check the converted value whatever the property's type.
        using (var strict = SingleEntityDbContext.Create(collection, ConfigureConvertedToDateTimeEvent))
        {
            strict.Entities.Add(new ConvertedToDateTimeEvent {Name = "a", Offset = offset, Text = text});
            AssertRejected(() => strict.SaveChanges(), "Kind=Unspecified");
        }

        using (var seed = SingleEntityDbContext.Create(
                   collection, ConfigureConvertedToDateTimeEvent, optionsBuilderAction: AllowNonUtc(collection)))
        {
            seed.Entities.Add(new ConvertedToDateTimeEvent {Name = "a", Offset = offset, Text = text});
            seed.SaveChanges();
        }

        // Not covered (see BREAKING-CHANGES.md): a query value is only checked against a property whose type is DateTime, so
        // these values are converted to Unspecified DateTime values and sent through the host time zone, as written above.
        using var db = SingleEntityDbContext.Create(
            collection, ConfigureConvertedToDateTimeEvent, optionsBuilderAction: allowNonUtc ? AllowNonUtc(collection) : null);
        Assert.Equal("a", db.Entities.Where(e => e.Offset == offset).Select(e => e.Name).Single());
        Assert.Equal("a", db.Entities.Where(e => e.Text == text).Select(e => e.Name).Single());
    }

#if !EF8
    private class Counter : BaseIdEntity
    {
        public int Count { get; set; }
        public DateTime Date { get; set; }
    }

    private IMongoCollection<Counter> SeedCounters(object? variant = null, [CallerMemberName] string? name = null)
    {
        var collection = Database.CreateCollection<Counter>(name, variant);
        using var db = SingleEntityDbContext.Create(collection);
        db.Entities.Add(new Counter {Count = 1, Date = B});
        db.Entities.Add(new Counter {Count = 2, Date = B});
        db.SaveChanges();
        return collection;
    }

    private static DateTime[] StoredDates(IMongoCollection<Counter> collection)
        => collection.Find(FilterDefinition<Counter>.Empty).ToList().OrderBy(c => c.Count).Select(c => c.Date).ToArray();

    [Theory]
    [InlineData(DateTimeKind.Unspecified)]
    [InlineData(DateTimeKind.Local)]
    public void ExecuteUpdate_self_referencing_setter_with_a_non_utc_value_is_rejected(DateTimeKind kind)
    {
        var collection = SeedCounters(kind);
        using var db = SingleEntityDbContext.Create(collection);
        var u = DateTime.SpecifyKind(B.AddDays(10), kind);

        // Ours is the exception thrown; AssertRejected also walks the InnerException chain in case EF or the driver wraps it.
        AssertRejected(() => db.Entities.ExecuteUpdate(s => s.SetProperty(e => e.Date, e => u.AddDays(e.Count))), $"Kind={kind}");
        AssertRejected(
            () => db.Entities.ExecuteUpdate(s => s.SetProperty(e => e.Date, e => e.Count > 1 ? u : e.Date)), $"Kind={kind}");
        AssertRejected(
            () => db.Entities.Where(e => e.Date < u).ExecuteUpdate(s => s.SetProperty(e => e.Count, e => e.Count + 1)), $"Kind={kind}");
        AssertRejected(() => db.Entities.Where(e => e.Date < u).ExecuteDelete(), "Counter.Date");
        AssertRejected(() => db.Entities.OrderBy(e => e.Count).Skip(1).Where(e => e.Date < u).ExecuteDelete(), "Counter.Date");

        Assert.Equal([B, B], StoredDates(collection));
        Assert.Equal(2, collection.CountDocuments(FilterDefinition<Counter>.Empty));
    }

    [Fact]
    public void ExecuteUpdate_self_referencing_setter_with_a_utc_value_writes_it()
    {
        var collection = SeedCounters();
        using var db = SingleEntityDbContext.Create(collection);
        var u = B.AddDays(10);

        db.Entities.ExecuteUpdate(s => s.SetProperty(e => e.Date, e => u.AddDays(e.Count)));

        Assert.Equal([u.AddDays(1), u.AddDays(2)], StoredDates(collection));
    }

    [Theory]
    [InlineData(DateTimeKind.Unspecified)]
    [InlineData(DateTimeKind.Local)]
    public void Opt_out_ExecuteUpdate_self_referencing_setter_converts_through_the_host_zone(DateTimeKind kind)
    {
        var collection = SeedCounters(kind);
        using var db = SingleEntityDbContext.Create(collection, optionsBuilderAction: AllowNonUtc(collection));
        var u = DateTime.SpecifyKind(B.AddDays(10), kind);

        db.Entities.ExecuteUpdate(s => s.SetProperty(e => e.Date, e => u.AddDays(e.Count)));

        Assert.Equal([u.ToUniversalTime().AddDays(1), u.ToUniversalTime().AddDays(2)], StoredDates(collection));
    }
#endif
}
