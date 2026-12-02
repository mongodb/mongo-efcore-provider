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
using System.Linq;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.EntityFrameworkCore.FunctionalTests.Utilities;
using MongoDB.EntityFrameworkCore.Infrastructure;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Query;

/// <summary>
/// A null parameter to StartsWith/EndsWith/Contains is resolved per execution, after translation, so it can't
/// fall back: it must match no rows (as EF relational does) rather than throw from regex escaping.
/// </summary>
public class NativeStringNullTermTests(TemporaryDatabaseFixture database) : IClassFixture<TemporaryDatabaseFixture>
{
    public class Row
    {
        public ObjectId Id { get; set; }
        public string Text { get; set; } = "";
    }

    [Fact]
    public void Null_parameter_term_matches_no_rows()
    {
        using var context = CreateSeededContext(nameof(Null_parameter_term_matches_no_rows));

        string? term = null;
        Assert.Empty(context.Entities.AsNoTracking().Where(x => x.Text.StartsWith(term!)).ToList());
        Assert.Empty(context.Entities.AsNoTracking().Where(x => x.Text.EndsWith(term!)).ToList());
        Assert.Empty(context.Entities.AsNoTracking().Where(x => x.Text.Contains(term!)).ToList());
    }

    [Fact]
    public void Negated_null_parameter_term_matches_all_rows()
    {
        using var context = CreateSeededContext(nameof(Negated_null_parameter_term_matches_all_rows));

        // EF relational folds a null pattern to false, so its negation is true for every row.
        string? term = null;
        Assert.Equal(2, context.Entities.AsNoTracking().Where(x => !x.Text.StartsWith(term!)).Count());
        Assert.Equal(2, context.Entities.AsNoTracking().Where(x => !x.Text.EndsWith(term!)).Count());
        Assert.Equal(2, context.Entities.AsNoTracking().Where(x => !x.Text.Contains(term!)).Count());
    }

    [Fact]
    public void Non_null_parameter_term_still_matches()
    {
        using var context = CreateSeededContext(nameof(Non_null_parameter_term_still_matches));

        var term = "ab";
        Assert.Single(context.Entities.AsNoTracking().Where(x => x.Text.StartsWith(term)).ToList());
    }

    private SingleEntityDbContext<Row> CreateSeededContext(string testName)
    {
        var collection = database.MongoDatabase.GetCollection<Row>(
            TemporaryDatabaseFixtureBase.CreateCollectionName(testName) + Guid.NewGuid().ToString("N")[..8]);
        collection.InsertMany([new Row { Text = "abc" }, new Row { Text = "xyz" }]);

        return SingleEntityDbContext.Create(
            collection,
            optionsBuilderAction: b =>
            {
                b.ConfigureWarnings(w => w.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning));
                new MongoDbContextOptionsBuilder(b).UseQueryProvider(MongoQueryProvider.NativeOnly);
            });
    }
}
