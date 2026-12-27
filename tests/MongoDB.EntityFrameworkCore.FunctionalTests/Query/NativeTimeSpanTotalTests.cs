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
using System.Collections.Generic;
using System.Linq;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.Driver.Linq;
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.FunctionalTests.Utilities;
using MongoDB.EntityFrameworkCore.Infrastructure;
using MongoDB.EntityFrameworkCore.Query.NativeTranslation;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Query;

/// <summary>
/// <c>(a - b).TotalDays</c>/<c>TotalHours</c>/<c>TotalMinutes</c>/<c>TotalSeconds</c>/<c>TotalMilliseconds</c> over
/// two <see cref="DateTime"/> values renders <c>$divide</c> of their <c>$subtract</c> (EF-246). The driver's LINQ
/// provider doesn't translate it, so only the native modes are compared with the in-memory result.
/// </summary>
public class NativeTimeSpanTotalTests(TemporaryDatabaseFixture database) : IClassFixture<TemporaryDatabaseFixture>
{
    public class Row
    {
        public int Id { get; set; }
        public DateTime Start { get; set; }
        public DateTime End { get; set; }
        public DateTime? Due { get; set; }
        public DateTimeOffset Logged { get; set; }
    }

    private static readonly DateTime Base = new(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static readonly Row[] Rows =
    [
        new() { Id = 1, Start = Base, End = Base.AddHours(12), Due = Base.AddDays(3), Logged = new DateTimeOffset(2020, 1, 1, 5, 0, 0, TimeSpan.FromHours(5)) },
        new() { Id = 2, Start = Base, End = Base.AddDays(2).AddMinutes(30), Due = null, Logged = new DateTimeOffset(2020, 1, 3, 0, 0, 0, TimeSpan.FromHours(-4)) },
        new() { Id = 3, Start = Base.AddDays(1), End = Base.AddDays(1).AddSeconds(90).AddMilliseconds(250), Due = Base.AddDays(10), Logged = new DateTimeOffset(2020, 1, 2, 6, 30, 0, TimeSpan.Zero) }
    ];

    [Theory]
    [InlineData("days")]
    [InlineData("hours")]
    [InlineData("minutes")]
    [InlineData("seconds")]
    [InlineData("milliseconds")]
    [InlineData("field_minus_parameter")]
    [InlineData("parameter_minus_field")]
    [InlineData("lifted_nullable")]
    [InlineData("negative")]
    [InlineData("utc_now_minus_field")]
    [InlineData("offset_utc_date_time")]
    public void Total_of_a_date_difference_filters_natively(string shape)
    {
        var collection = Seed(nameof(Total_of_a_date_difference_filters_natively) + shape);
        var since = Base.AddHours(6);
        Func<Row, bool> expected = shape switch
        {
            "days" => r => (r.End - r.Start).TotalDays > 1,
            "hours" => r => (r.End - r.Start).TotalHours >= 12,
            "minutes" => r => (r.End - r.Start).TotalMinutes < 2,
            "seconds" => r => (r.End - r.Start).TotalSeconds == 90.25,
            "milliseconds" => r => (r.End - r.Start).TotalMilliseconds > 90_000,
            "field_minus_parameter" => r => (r.End - since).TotalHours > 12,
            "parameter_minus_field" => r => (since - r.Start).TotalHours > 0,
            "negative" => r => (r.Start - r.End).TotalHours < -24,
            "utc_now_minus_field" => r => (DateTime.UtcNow - r.Start).TotalDays > 365,
            "offset_utc_date_time" => r => (r.Logged.UtcDateTime - r.Start).TotalHours >= 24,
            _ => r => r.Due.HasValue && (r.Due - r.Start).Value.TotalDays > 5
        };

        foreach (var mode in new[] { MongoQueryProvider.NativeOnly, MongoQueryProvider.Native })
        {
            using var db = Create(collection, mode);
            var q = db.Entities.AsNoTracking();
            q = shape switch
            {
                "days" => q.Where(r => (r.End - r.Start).TotalDays > 1),
                "hours" => q.Where(r => (r.End - r.Start).TotalHours >= 12),
                "minutes" => q.Where(r => (r.End - r.Start).TotalMinutes < 2),
                "seconds" => q.Where(r => (r.End - r.Start).TotalSeconds == 90.25),
                "milliseconds" => q.Where(r => (r.End - r.Start).TotalMilliseconds > 90_000),
                "field_minus_parameter" => q.Where(r => (r.End - since).TotalHours > 12),
                "parameter_minus_field" => q.Where(r => (since - r.Start).TotalHours > 0),
                "negative" => q.Where(r => (r.Start - r.End).TotalHours < -24),
                "utc_now_minus_field" => q.Where(r => (DateTime.UtcNow - r.Start).TotalDays > 365),
                "offset_utc_date_time" => q.Where(r => (r.Logged.UtcDateTime - r.Start).TotalHours >= 24),
                _ => q.Where(r => r.Due.HasValue && (r.Due - r.Start).Value.TotalDays > 5)
            };

            var ids = q.OrderBy(r => r.Id).Select(r => r.Id).ToList();
            Assert.Equal(Rows.Where(expected).Select(r => r.Id).ToList(), ids);
            Assert.NotEmpty(ids);
        }
    }

    [Fact]
    public void Total_of_a_date_difference_projects_as_double()
    {
        var collection = Seed(nameof(Total_of_a_date_difference_projects_as_double));
        foreach (var mode in new[] { MongoQueryProvider.NativeOnly, MongoQueryProvider.Native })
        {
            using var db = Create(collection, mode);
            var totals = db.Entities.AsNoTracking()
                .OrderBy(r => r.Id)
                .Select(r => (r.End - r.Start).TotalHours)
                .ToList();

            Assert.Equal(Rows.Select(r => (r.End - r.Start).TotalHours).ToList(), totals);
        }
    }

    [Fact]
    public void Total_of_a_negative_date_difference_projects_as_double()
    {
        var collection = Seed(nameof(Total_of_a_negative_date_difference_projects_as_double));
        foreach (var mode in new[] { MongoQueryProvider.NativeOnly, MongoQueryProvider.Native })
        {
            using var db = Create(collection, mode);
            var totals = db.Entities.AsNoTracking()
                .OrderBy(r => r.Id)
                .Select(r => (r.Start - r.End).TotalMinutes)
                .ToList();

            Assert.Equal(Rows.Select(r => (r.Start - r.End).TotalMinutes).ToList(), totals);
        }
    }

    [Fact]
    public void Total_of_a_date_difference_orders_natively()
    {
        var collection = Seed(nameof(Total_of_a_date_difference_orders_natively));
        foreach (var mode in new[] { MongoQueryProvider.NativeOnly, MongoQueryProvider.Native })
        {
            using var db = Create(collection, mode);
            var ids = db.Entities.AsNoTracking()
                .OrderByDescending(r => (r.End - r.Start).TotalSeconds)
                .Select(r => r.Id)
                .ToList();

            Assert.Equal(Rows.OrderByDescending(r => (r.End - r.Start).TotalSeconds).Select(r => r.Id).ToList(), ids);
        }
    }

    [Fact]
    public void Sum_and_Average_of_a_date_difference_total_run_natively()
    {
        var collection = Seed(nameof(Sum_and_Average_of_a_date_difference_total_run_natively));
        foreach (var mode in new[] { MongoQueryProvider.NativeOnly, MongoQueryProvider.Native })
        {
            using var db = Create(collection, mode);
            var sum = db.Entities.AsNoTracking().Sum(r => (r.End - r.Start).TotalHours);
            var average = db.Entities.AsNoTracking().Average(r => (r.End - r.Start).TotalHours);

            Assert.Equal(Rows.Sum(r => (r.End - r.Start).TotalHours), sum, 1e-9);
            Assert.Equal(Rows.Average(r => (r.End - r.Start).TotalHours), average, 1e-9);
        }
    }

    // A group key or accumulator over a nullable difference must not read a null date as 0: C#'s `.Value` throws.
    [Fact]
    public void GroupBy_key_over_a_nullable_date_difference_goes_native_for_non_null_rows()
    {
        var collection = Seed(nameof(GroupBy_key_over_a_nullable_date_difference_goes_native_for_non_null_rows));
        using var db = Create(collection, MongoQueryProvider.NativeOnly);

        var native = db.Entities.AsNoTracking().Where(r => r.Due != null)
            .GroupBy(r => (r.Due - r.Start)!.Value.TotalDays).Select(g => new { g.Key, C = g.Count() }).OrderBy(g => g.Key).ToList();

        Assert.Equal(
            Rows.Where(r => r.Due != null).GroupBy(r => (r.Due - r.Start)!.Value.TotalDays)
                .Select(g => (g.Key, g.Count())).OrderBy(g => g.Key).ToList(),
            native.Select(g => (g.Key, g.C)).ToList());
    }

    [Theory]
    [InlineData(MongoQueryProvider.NativeOnly)]
    [InlineData(MongoQueryProvider.Native)]
    public void GroupBy_key_over_a_null_date_difference_throws_like_CSharp(MongoQueryProvider mode)
    {
        var collection = Seed(nameof(GroupBy_key_over_a_null_date_difference_throws_like_CSharp) + mode);
        using var db = Create(collection, mode);

        var ex = Assert.Throws<InvalidOperationException>(() => db.Entities.AsNoTracking()
            .GroupBy(r => (r.Due - r.Start)!.Value.TotalDays).Select(g => new { g.Key, C = g.Count() }).ToList());
        Assert.Equal(NullableValueMessage(), ex.Message);
    }

    [Fact]
    public void GroupBy_Max_over_a_nullable_date_difference_declines()
    {
        var collection = Seed(nameof(GroupBy_Max_over_a_nullable_date_difference_declines));
        using var db = Create(collection, MongoQueryProvider.NativeOnly);

        Assert.Throws<NativeTranslationNotSupportedException>(() => db.Entities.AsNoTracking()
            .GroupBy(r => r.Due == null).Select(g => new { g.Key, M = g.Max(r => (r.Due - r.Start)!.Value.TotalHours) }).ToList());
    }

    [Fact]
    public void Driver_linq_does_not_translate_it()
    {
        var collection = Seed(nameof(Driver_linq_does_not_translate_it));
        using var db = Create(collection, MongoQueryProvider.DriverLinq);
        Assert.Throws<ExpressionNotSupportedException>(
            () => db.Entities.Where(r => (r.End - r.Start).TotalDays > 1).Select(r => r.Id).ToList());
    }

    [Theory]
    [InlineData("left")]
    [InlineData("right")]
    public void Local_kind_property_declines(string operand)
    {
        // C# subtracts the local wall-clock ticks; the server subtracts UTC instants, which differ across a DST change.
        var collection = Seed(nameof(Local_kind_property_declines) + operand);
        using var db = Create(
            collection,
            MongoQueryProvider.NativeOnly,
            b =>
            {
                if (operand == "left")
                    b.Entity<Row>().Property(r => r.End).HasDateTimeKind(DateTimeKind.Local);
                else
                    b.Entity<Row>().Property(r => r.Start).HasDateTimeKind(DateTimeKind.Local);
            });
        Assert.Throws<NativeTranslationNotSupportedException>(
            () => db.Entities.Where(r => (r.End - r.Start).TotalDays > 1).Select(r => r.Id).ToList());
    }

    // A date stored as something other than a BSON date can't go through $subtract as a date.
    [Theory]
    [InlineData("string")]
    [InlineData("int64")]
    public void Operand_not_stored_as_a_date_declines(string storage)
    {
        var collection = database.MongoDatabase.GetCollection<Row>(
            TemporaryDatabaseFixtureBase.CreateCollectionName(nameof(Operand_not_stored_as_a_date_declines) + storage)
            + Guid.NewGuid().ToString("N")[..8]);
        using var db = Create(
            collection,
            MongoQueryProvider.NativeOnly,
            b =>
            {
                if (storage == "string")
                    b.Entity<Row>().Property(r => r.Start).HasConversion<string>();
                else
                    b.Entity<Row>().Property(r => r.Start).HasBsonRepresentation(BsonType.Int64);
            });
        Assert.Throws<NativeTranslationNotSupportedException>(
            () => db.Entities.Where(r => (r.End - r.Start).TotalDays > 1).Select(r => r.Id).ToList());
    }

    private static string NullableValueMessage()
    {
        try
        {
            _ = ((int?)null)!.Value;
        }
        catch (InvalidOperationException e)
        {
            return e.Message;
        }

        throw new InvalidOperationException("unreachable");
    }

    private static SingleEntityDbContext<Row> Create(
        IMongoCollection<Row> collection, MongoQueryProvider mode, Action<ModelBuilder>? modelBuilderAction = null)
        => SingleEntityDbContext.Create(
            collection,
            modelBuilderAction,
            optionsBuilderAction: b =>
            {
                b.ConfigureWarnings(w => w.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning));
                new MongoDbContextOptionsBuilder(b).UseQueryProvider(mode);
            });

    private IMongoCollection<Row> Seed(string testName)
    {
        var name = TemporaryDatabaseFixtureBase.CreateCollectionName(testName) + Guid.NewGuid().ToString("N")[..8];
        var collection = database.MongoDatabase.GetCollection<Row>(name);
        collection.InsertMany(Rows.Select(r => new Row { Id = r.Id, Start = r.Start, End = r.End, Due = r.Due, Logged = r.Logged }));
        return collection;
    }
}
