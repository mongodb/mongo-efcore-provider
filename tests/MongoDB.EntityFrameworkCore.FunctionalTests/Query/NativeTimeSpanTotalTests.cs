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
using MongoDB.Driver;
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
    }

    private static readonly DateTime Base = new(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static readonly Row[] Rows =
    [
        new() { Id = 1, Start = Base, End = Base.AddHours(12), Due = Base.AddDays(3) },
        new() { Id = 2, Start = Base, End = Base.AddDays(2).AddMinutes(30), Due = null },
        new() { Id = 3, Start = Base.AddDays(1), End = Base.AddDays(1).AddSeconds(90).AddMilliseconds(250), Due = Base.AddDays(10) }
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
    public void Driver_linq_does_not_translate_it()
    {
        var collection = Seed(nameof(Driver_linq_does_not_translate_it));
        using var db = Create(collection, MongoQueryProvider.DriverLinq);
        Assert.ThrowsAny<Exception>(
            () => db.Entities.Where(r => (r.End - r.Start).TotalDays > 1).Select(r => r.Id).ToList());
    }

    [Fact]
    public void Local_kind_property_declines()
    {
        // C# subtracts the local wall-clock ticks; the server subtracts UTC instants, which differ across a DST change.
        var collection = Seed(nameof(Local_kind_property_declines));
        using var db = Create(collection, MongoQueryProvider.NativeOnly, b => b.Entity<Row>().Property(r => r.End).HasDateTimeKind(DateTimeKind.Local));
        Assert.Throws<NativeTranslationNotSupportedException>(
            () => db.Entities.Where(r => (r.End - r.Start).TotalDays > 1).Select(r => r.Id).ToList());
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
        collection.InsertMany(Rows.Select(r => new Row { Id = r.Id, Start = r.Start, End = r.End, Due = r.Due }));
        return collection;
    }
}
