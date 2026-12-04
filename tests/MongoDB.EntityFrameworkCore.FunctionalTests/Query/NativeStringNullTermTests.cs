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
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.EntityFrameworkCore.Diagnostics;
using MongoDB.EntityFrameworkCore.FunctionalTests.Utilities;
using MongoDB.EntityFrameworkCore.Infrastructure;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Query;

/// <summary>
/// A null term to StartsWith/EndsWith/Contains matches no rows, as EF relational does (the negation matches every
/// row, including rows whose field is null or missing). A parameter is resolved per execution, after translation, so
/// it can't fall back and used to throw from regex escaping; a literal null is folded at translation time, where it
/// used to reach the server as a null <c>$indexOfCP</c> operand.
/// </summary>
public class NativeStringNullTermTests(TemporaryDatabaseFixture database) : IClassFixture<TemporaryDatabaseFixture>
{
    public class Row
    {
        public ObjectId Id { get; set; }
        public string? Text { get; set; }
    }

    // value, null, and missing (no Text element at all)
    private const int RowCount = 3;

    public static TheoryData<MongoQueryProvider> Modes => new() { MongoQueryProvider.Native, MongoQueryProvider.NativeOnly };

    [Theory]
    [MemberData(nameof(Modes))]
    public void Null_parameter_term_matches_no_rows(MongoQueryProvider mode)
    {
        using var context = CreateSeededContext(nameof(Null_parameter_term_matches_no_rows), mode);

        string? term = null;
        Assert.Empty(context.Entities.AsNoTracking().Where(x => x.Text!.StartsWith(term!)).ToList());
        Assert.Empty(context.Entities.AsNoTracking().Where(x => x.Text!.EndsWith(term!)).ToList());
        Assert.Empty(context.Entities.AsNoTracking().Where(x => x.Text!.Contains(term!)).ToList());
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void Negated_null_parameter_term_matches_every_row_including_null_and_missing(MongoQueryProvider mode)
    {
        using var context = CreateSeededContext(nameof(Negated_null_parameter_term_matches_every_row_including_null_and_missing), mode);

        string? term = null;
        Assert.Equal(RowCount, context.Entities.AsNoTracking().Count(x => !x.Text!.StartsWith(term!)));
        Assert.Equal(RowCount, context.Entities.AsNoTracking().Count(x => !x.Text!.EndsWith(term!)));
        Assert.Equal(RowCount, context.Entities.AsNoTracking().Count(x => !x.Text!.Contains(term!)));
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void Literal_null_term_matches_no_rows_and_its_negation_every_row(MongoQueryProvider mode)
    {
        using var context = CreateSeededContext(nameof(Literal_null_term_matches_no_rows_and_its_negation_every_row), mode);

        Assert.Empty(context.Entities.AsNoTracking().Where(x => x.Text!.StartsWith((string)null!)).ToList());
        Assert.Empty(context.Entities.AsNoTracking().Where(x => x.Text!.EndsWith((string)null!)).ToList());
        Assert.Empty(context.Entities.AsNoTracking().Where(x => x.Text!.Contains((string)null!)).ToList());
        Assert.Equal(RowCount, context.Entities.AsNoTracking().Count(x => !x.Text!.StartsWith((string)null!)));
        Assert.Equal(RowCount, context.Entities.AsNoTracking().Count(x => !x.Text!.Contains((string)null!)));
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void Same_query_re_executed_null_then_value_then_null_resolves_the_term_per_execution(MongoQueryProvider mode)
    {
        using var context = CreateSeededContext(nameof(Same_query_re_executed_null_then_value_then_null_resolves_the_term_per_execution), mode);

        List<string?> Run(string? term)
            => context.Entities.AsNoTracking().Where(x => x.Text!.StartsWith(term!)).Select(x => x.Text).ToList();

        Assert.Empty(Run(null));
        Assert.Equal(["abc"], Run("ab"));
        Assert.Empty(Run(null));
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void Case_insensitive_null_term_matches_no_rows(MongoQueryProvider mode)
    {
        using var context = CreateSeededContext(nameof(Case_insensitive_null_term_matches_no_rows), mode);

        string? term = null;
        Assert.Empty(context.Entities.AsNoTracking()
            .Where(x => x.Text!.StartsWith(term!, StringComparison.OrdinalIgnoreCase)).ToList());
        Assert.Equal(RowCount, context.Entities.AsNoTracking()
            .Count(x => !x.Text!.StartsWith(term!, StringComparison.OrdinalIgnoreCase)));
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void Projection_of_a_null_term_is_false_and_its_negation_true(MongoQueryProvider mode)
    {
        using var context = CreateSeededContext(nameof(Projection_of_a_null_term_is_false_and_its_negation_true), mode);

        string? term = null;
        var plain = context.Entities.AsNoTracking().Where(x => x.Text == "abc")
            .Select(x => x.Text!.StartsWith(term!)).ToList();
        var negated = context.Entities.AsNoTracking().Where(x => x.Text == "abc")
            .Select(x => !x.Text!.StartsWith(term!)).ToList();

        Assert.Equal([false], plain);
        Assert.Equal([true], negated);
    }

    [Fact]
    public void Like_with_a_null_pattern_is_not_translated_natively()
    {
        // Like only translates a constant string pattern. A null pattern declines, so NativeOnly reports it
        // rather than answering; pinned so a future change has to choose the null semantics deliberately.
        using var context = CreateSeededContext(nameof(Like_with_a_null_pattern_is_not_translated_natively), MongoQueryProvider.NativeOnly);

        string? pattern = null;
        Assert.ThrowsAny<Exception>(() => context.Entities.AsNoTracking()
            .Where(x => EF.Functions.Like(x.Text!, pattern!)).ToList());
    }

    [Fact]
    public void Null_parameter_renders_never_match_regex_and_its_complement()
    {
        using var context = CreateSeededContext(
            nameof(Null_parameter_renders_never_match_regex_and_its_complement), MongoQueryProvider.NativeOnly, out var spy);

        string? term = null;
        _ = context.Entities.AsNoTracking().Where(x => x.Text!.StartsWith(term!)).ToList();
        var plain = spy.GetLogMessageByEventId(MongoEventId.ExecutedMqlQuery)!;
        Assert.Contains("(?!)", plain);
        Assert.DoesNotContain("$not", plain);

        // The spy returns a single message per event id, so the negated form runs on its own context.
        using var negatedContext = CreateSeededContext(
            nameof(Null_parameter_renders_never_match_regex_and_its_complement) + "Not", MongoQueryProvider.NativeOnly, out var negatedSpy);
        _ = negatedContext.Entities.AsNoTracking().Where(x => !x.Text!.StartsWith(term!)).ToList();
        var negated = negatedSpy.GetLogMessageByEventId(MongoEventId.ExecutedMqlQuery)!;
        Assert.Contains("$not", negated);
        Assert.Contains("(?!)", negated);
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void Non_null_parameter_term_still_matches(MongoQueryProvider mode)
    {
        using var context = CreateSeededContext(nameof(Non_null_parameter_term_still_matches), mode);

        var term = "ab";
        Assert.Equal(["abc"], context.Entities.AsNoTracking().Where(x => x.Text!.StartsWith(term)).Select(x => x.Text).ToList());
    }

    // Known divergence, deliberately pinned: EF relational returns no rows for !Regex.IsMatch(f, null)
    // (NOT NULL is NULL), while a null Regex.IsMatch pattern here renders the same never-match regex, whose
    // negation matches every row. Change this test if the divergence is ever closed.
    [Fact]
    public void Null_Regex_IsMatch_pattern_negation_matches_every_row_unlike_relational()
    {
        using var context = CreateSeededContext(
            nameof(Null_Regex_IsMatch_pattern_negation_matches_every_row_unlike_relational), MongoQueryProvider.NativeOnly);

        string? pattern = null;
        Assert.Empty(context.Entities.AsNoTracking().Where(x => Regex.IsMatch(x.Text!, pattern!)).ToList());
        Assert.Equal(RowCount, context.Entities.AsNoTracking().Count(x => !Regex.IsMatch(x.Text!, pattern!)));
    }

    private SingleEntityDbContext<Row> CreateSeededContext(string testName, MongoQueryProvider mode)
        => CreateSeededContext(testName, mode, out _);

    private SingleEntityDbContext<Row> CreateSeededContext(string testName, MongoQueryProvider mode, out SpyLoggerProvider spy)
    {
        var name = TemporaryDatabaseFixtureBase.CreateCollectionName(testName) + Guid.NewGuid().ToString("N")[..8];
        var collection = database.MongoDatabase.GetCollection<Row>(name);
        collection.InsertMany([new Row { Text = "abc" }, new Row { Text = null }]);
        // A document with no Text element at all (distinct from BSON null).
        database.MongoDatabase.GetCollection<BsonDocument>(name).InsertOne(new BsonDocument());

        var (loggerFactory, provider) = SpyLoggerProvider.Create();
        spy = provider;

        return SingleEntityDbContext.Create(
            collection,
            loggerFactory,
            optionsBuilderAction: b =>
            {
                b.ConfigureWarnings(w => w.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning));
                b.EnableSensitiveDataLogging();
                new MongoDbContextOptionsBuilder(b).UseQueryProvider(mode);
            });
    }
}
