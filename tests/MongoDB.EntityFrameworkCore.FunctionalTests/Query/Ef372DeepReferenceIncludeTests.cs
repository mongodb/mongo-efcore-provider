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
using System.Threading;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using MongoDB.EntityFrameworkCore.Diagnostics;
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.FunctionalTests.Utilities;
using MongoDB.EntityFrameworkCore.Infrastructure;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Query;

/// <summary>
/// A reference <c>Include</c>/<c>ThenInclude</c> chain of three or more hops must scope each transitive hop's
/// <c>localField</c> under the previous hop's lookup alias; an unprefixed field makes <c>$unwind</c> drop every
/// row (silent wrong data). See <c>MongoQueryableMethodTranslatingExpressionVisitor.RebindInnerShaperToOuterQuery</c>.
/// <para>
/// Tests discriminate on row count plus an MQL pin on <c>localField</c>. Navigation-equality alone is not
/// enough: identity fix-up can repair the graph over a wrong-field <c>$lookup</c>, so no root-level field
/// shares a name with an intermediate FK.
/// </para>
/// </summary>
public class Ef372DeepReferenceIncludeTests(TemporaryDatabaseFixture database)
    : IClassFixture<TemporaryDatabaseFixture>
{
    // Three-hop ThenInclude, both query providers.

    [Theory]
    [InlineData(MongoQueryProvider.Native)]
    [InlineData(MongoQueryProvider.DriverLinq)]
    public void Three_hop_reference_ThenInclude_returns_every_row(MongoQueryProvider mode)
    {
        using var db = CreateContext(mode, nameof(Three_hop_reference_ThenInclude_returns_every_row));

        var results = db.Roots
            .Include(r => r.Mid)
            .ThenInclude(m => m.Leaf)
            .ThenInclude(l => l.Tip)
            .ToList();

        Assert.Equal(3, results.Count);
        Assert.All(results, r => Assert.NotNull(r.Mid));
        Assert.All(results, r => Assert.NotNull(r.Mid.Leaf));
        Assert.All(results, r => Assert.NotNull(r.Mid.Leaf.Tip));
        Assert.Equal(["T1", "T2", "T3"], results.Select(r => r.Mid.Leaf.Tip.Label).OrderBy(x => x));
    }

    [Fact]
    public void Two_hop_reference_ThenInclude_goes_native()
    {
        // The lowerer must emit the transitive $lookup, not just recognize it.
        using var db = CreateContext(MongoQueryProvider.NativeOnly,
            nameof(Two_hop_reference_ThenInclude_goes_native), out var spyLogger);

        var results = db.Roots.Include(r => r.Mid).ThenInclude(m => m.Leaf).ToList();

        Assert.Equal(3, results.Count);
        Assert.All(results, r => Assert.NotNull(r.Mid));
        Assert.All(results, r => Assert.NotNull(r.Mid.Leaf));
        Assert.Equal(["L1", "L2", "L3"], results.Select(r => r.Mid.Leaf.Label).OrderBy(x => x));

        var mql = spyLogger.GetLogMessageByEventId(MongoEventId.ExecutedMqlQuery);
        Assert.Contains("\"localField\" : \"MidId\"", mql);
        Assert.Contains("\"localField\" : \"_lookup_Mid.LeafId\"", mql);
    }

    // MQL pin: hop 3's localField must be scoped under hop 2's lookup alias.

    [Fact]
    public void Three_hop_reference_ThenInclude_prefixes_the_third_localField()
    {
        using var db = CreateContext(MongoQueryProvider.Native,
            nameof(Three_hop_reference_ThenInclude_prefixes_the_third_localField), out var spyLogger);

        var results = db.Roots
            .Include(r => r.Mid)
            .ThenInclude(m => m.Leaf)
            .ThenInclude(l => l.Tip)
            .ToList();

        Assert.Equal(3, results.Count);

        spyLogger.AssertExecutedMqlContains("\"localField\" : \"_lookup_Leaf.TipId\"");
    }

    // User-authored chained Join of 3 levels.

    [Theory]
    [InlineData(MongoQueryProvider.Native)]
    [InlineData(MongoQueryProvider.DriverLinq)]
    public void Three_level_user_authored_chained_Join_returns_every_row(MongoQueryProvider mode)
    {
        using var db = CreateContext(mode, nameof(Three_level_user_authored_chained_Join_returns_every_row),
            out var spyLogger);

        var results = db.Roots
            .Join(db.Mids, r => r.MidId, m => m.Id, (r, m) => new { r, m })
            .Join(db.Leaves, x => x.m.LeafId, l => l.Id, (x, l) => new { x.r, x.m, l })
            .Join(db.Tips, x => x.l.TipId, t => t.Id, (x, t) => x.r.Name + "|" + t.Label)
            .ToList();

        Assert.Equal(3, results.Count);
        Assert.Equal(["R1|T1", "R2|T2", "R3|T3"], results.OrderBy(x => x));

        spyLogger.AssertExecutedMqlContains("\"localField\" : \"_lookup_Leaf.TipId\"");
    }

    // No over-prefixing at depth 1 and 2.

    [Fact]
    public void One_hop_reference_Include_localField_is_unprefixed()
    {
        using var db = CreateContext(MongoQueryProvider.Native,
            nameof(One_hop_reference_Include_localField_is_unprefixed), out var spyLogger);

        var results = db.Roots.Include(r => r.Mid).ToList();

        Assert.Equal(3, results.Count);
        spyLogger.AssertExecutedMqlContains("\"localField\" : \"MidId\"");
        Assert.DoesNotContain("\"localField\" : \"_lookup_Mid.MidId\"",
            spyLogger.GetLogMessageByEventId(MongoEventId.ExecutedMqlQuery));
    }

    [Fact]
    public void Two_hop_reference_ThenInclude_prefixes_only_the_second_localField()
    {
        using var db = CreateContext(MongoQueryProvider.Native,
            nameof(Two_hop_reference_ThenInclude_prefixes_only_the_second_localField), out var spyLogger);

        var results = db.Roots.Include(r => r.Mid).ThenInclude(m => m.Leaf).ToList();

        Assert.Equal(3, results.Count);
        Assert.All(results, r => Assert.NotNull(r.Mid.Leaf));

        var mql = spyLogger.GetLogMessageByEventId(MongoEventId.ExecutedMqlQuery);
        Assert.Contains("\"localField\" : \"MidId\"", mql);
        Assert.Contains("\"localField\" : \"_lookup_Mid.LeafId\"", mql);
    }

    // Depth 4: a fix that walks one level up instead of following the chain fails here.

    [Fact]
    public void Four_hop_reference_ThenInclude_prefixes_the_fourth_localField()
    {
        using var db = CreateContext(MongoQueryProvider.Native,
            nameof(Four_hop_reference_ThenInclude_prefixes_the_fourth_localField), out var spyLogger);

        var results = db.Roots
            .Include(r => r.Mid)
            .ThenInclude(m => m.Leaf)
            .ThenInclude(l => l.Tip)
            .ThenInclude(t => t.Nub)
            .ToList();

        Assert.Equal(3, results.Count);
        Assert.All(results, r => Assert.NotNull(r.Mid.Leaf.Tip.Nub));
        Assert.Equal(["N1", "N2", "N3"], results.Select(r => r.Mid.Leaf.Tip.Nub.Label).OrderBy(x => x));

        var mql = spyLogger.GetLogMessageByEventId(MongoEventId.ExecutedMqlQuery);
        Assert.Contains("\"localField\" : \"_lookup_Leaf.TipId\"", mql);
        Assert.Contains("\"localField\" : \"_lookup_Tip.NubId\"", mql);
    }

    // Left-outer twin: an optional navigation lowers to LeftJoin via TranslateLeftJoin. Row count can't
    // discriminate (left-outer $unwind keeps the row), so assert navigations and MQL (no inner $match on the lookup array).

    [Fact]
    public void Three_hop_OPTIONAL_reference_ThenInclude_prefixes_the_third_localField()
    {
        using var db = CreateOptionalContext(
            nameof(Three_hop_OPTIONAL_reference_ThenInclude_prefixes_the_third_localField), out var spyLogger);

        var query = db.OptRoots
            .Include(r => r.Mid)
            .ThenInclude(m => m!.Leaf)
            .ThenInclude(l => l!.Tip);

        var results = query.ToList();

        Assert.Equal(3, results.Count);
        Assert.All(results, r => Assert.NotNull(r.Mid));
        Assert.All(results, r => Assert.NotNull(r.Mid!.Leaf));
        Assert.All(results, r => Assert.NotNull(r.Mid!.Leaf!.Tip));
        Assert.Equal(["OT1", "OT2", "OT3"], results.Select(r => r.Mid!.Leaf!.Tip!.Label).OrderBy(x => x));

        var mql = spyLogger.GetLogMessageByEventId(MongoEventId.ExecutedMqlQuery);
        Assert.Contains("\"localField\" : \"_lookup_Mid.LeafId\"", mql);
        Assert.Contains("\"localField\" : \"_lookup_Leaf.TipId\"", mql);
        // Left-outer: the lookups keep their outer rows (no inner-join $match on the lookup array).
        Assert.Contains("\"$set\" : { \"_lookup_Tip\" : { \"$arrayElemAt\"", mql);
        Assert.DoesNotContain("\"$exists\" : true", mql);
    }

    // Two same-typed navigations (Order.Buyer / Order.Approver): prefix resolution reads the navigation a prior
    // join recorded. The mids point at different leaves ("A" and "B") so a wrong prefix shows as wrong data.

    [Theory]
    [InlineData(MongoQueryProvider.Native)]
    [InlineData(MongoQueryProvider.DriverLinq)]
    public void Two_same_typed_navigations_single_branch_ThenInclude_returns_correct_rows(MongoQueryProvider mode)
    {
        using var db = CreateAmbiguousContext(
            nameof(Two_same_typed_navigations_single_branch_ThenInclude_returns_correct_rows), mode,
            out var spyLogger);

        var results = db.AmbRoots
            .Include(r => r.PrimaryMid).ThenInclude(m => m.Leaf)
            .ToList();

        Assert.Single(results);
        Assert.Equal("AM1", results[0].PrimaryMid.Label);

        // The other navigation reaches "B", so resolving off the wrong one yields "B" or a null navigation.
        Assert.NotNull(results[0].PrimaryMid.Leaf);
        Assert.Equal("A", results[0].PrimaryMid.Leaf.Label);

        spyLogger.AssertExecutedMqlContains("\"localField\" : \"_lookup_PrimaryMid.LeafId\"");
    }

    [Theory]
    [InlineData(MongoQueryProvider.Native)]
    [InlineData(MongoQueryProvider.DriverLinq)]
    public void Two_same_typed_navigations_sibling_ThenIncludes_return_both_branches(MongoQueryProvider mode)
    {
        using var db = CreateAmbiguousContext(
            nameof(Two_same_typed_navigations_sibling_ThenIncludes_return_both_branches), mode, out var spyLogger);

        // Both branches at once: the "through" join is resolved positionally via the key selector's Outer/Inner
        // chain, and each join gets its own $lookup alias (later duplicates are suffixed), so neither is dropped.
        var results = db.AmbRoots
            .Include(r => r.PrimaryMid).ThenInclude(m => m.Leaf)
            .Include(r => r.SecondaryMid).ThenInclude(m => m.Leaf)
            .ToList();

        Assert.Single(results);
        Assert.Equal("AM1", results[0].PrimaryMid.Label);
        Assert.Equal("AM2", results[0].SecondaryMid.Label);

        // Distinct leaves make a wrong intermediate visible. Never assert merely != null: identity fix-up can
        // repair the graph over a wrong-field $lookup.
        Assert.Equal("A", results[0].PrimaryMid.Leaf.Label);
        Assert.Equal("B", results[0].SecondaryMid.Leaf.Label);

        // Fix-up can repair even a crossed pair once both leaves are tracked, so pin the MQL: two transitive
        // $lookups, each under its own intermediate's alias, the second's "as" suffixed.
        var mql = spyLogger.GetLogMessageByEventId(MongoEventId.ExecutedMqlQuery);
        Assert.Contains("\"localField\" : \"_lookup_PrimaryMid.LeafId\"", mql);
        Assert.Contains("\"localField\" : \"_lookup_SecondaryMid.LeafId\"", mql);
        Assert.Contains("\"as\" : \"_lookup_Leaf\"", mql);
        Assert.Contains("\"as\" : \"_lookup_Leaf_1\"", mql);
    }

    [Theory]
    [InlineData(MongoQueryProvider.Native)]
    [InlineData(MongoQueryProvider.DriverLinq)]
    public void Two_same_typed_navigations_second_branch_only_returns_the_second_branch(MongoQueryProvider mode)
    {
        using var db = CreateAmbiguousContext(
            nameof(Two_same_typed_navigations_second_branch_only_returns_the_second_branch), mode, out var spyLogger);

        // The second same-typed navigation on its own. Each join carries the navigation it resolved plus its own
        // $lookup, so the flattening pass doesn't re-derive a prior join's lookup by target type (which would
        // always name "_lookup_PrimaryMid").
        var results = db.AmbRoots
            .Include(r => r.SecondaryMid).ThenInclude(m => m.Leaf)
            .ToList();

        Assert.Single(results);

        // PrimaryMid reaches "A" and SecondaryMid "B", so the wrong branch yields "AM1"/"A" or null.
        Assert.Equal("AM2", results[0].SecondaryMid.Label);
        Assert.Equal("B", results[0].SecondaryMid.Leaf.Label);

        // The un-Included sibling branch stays unloaded — nothing pulled PrimaryMid into the graph.
        Assert.Null(results[0].PrimaryMid);

        // Pin the MQL as well: the $lookup chain must be rooted on SecondaryMidId, not on PrimaryMidId.
        var mql = spyLogger.GetLogMessageByEventId(MongoEventId.ExecutedMqlQuery);
        Assert.Contains("\"localField\" : \"SecondaryMidId\"", mql);
        Assert.Contains("\"localField\" : \"_lookup_SecondaryMid.LeafId\"", mql);
        Assert.DoesNotContain("_lookup_PrimaryMid", mql);
    }

    // localField alias must come from the navigation name, not the target type name (Mid.Next is an AltLeaf).

    [Fact]
    public void Three_hop_chain_localField_alias_comes_from_the_navigation_name()
    {
        using var db = CreateAltContext(
            nameof(Three_hop_chain_localField_alias_comes_from_the_navigation_name), out var spyLogger);

        var results = db.AltRoots
            .Include(r => r.Mid)
            .ThenInclude(m => m.Next)
            .ThenInclude(n => n.Tip)
            .ToList();

        Assert.Equal(2, results.Count);
        Assert.Equal(["AT1", "AT2"], results.Select(r => r.Mid.Next.Tip.Label).OrderBy(x => x));

        var mql = spyLogger.GetLogMessageByEventId(MongoEventId.ExecutedMqlQuery);
        Assert.Contains("\"localField\" : \"_lookup_Next.TipId\"", mql);
        Assert.DoesNotContain("_lookup_AltLeaf", mql);
    }

    // Transitive hop through a navigation-less first hop (bare key-equality Join): the second hop must be scoped
    // under the first hop's alias (unscoped, it silently returned 0 rows).

    [Theory]
    [InlineData(MongoQueryProvider.Native)]
    [InlineData(MongoQueryProvider.DriverLinq)]
    public void Join_chain_with_no_model_navigation_returns_every_row(MongoQueryProvider mode)
    {
        using var db = CreateNavlessContext(
            nameof(Join_chain_with_no_model_navigation_returns_every_row), mode, out var spyLogger);

        var results = db.NoNavRoots
            .Join(db.NoNavMids, r => r.MidKey, m => m.Id, (r, m) => new { r, m })
            .Join(db.NoNavLeaves, x => x.m.LeafId, l => l.Id, (x, l) => x.r.Name + "|" + l.Label)
            .ToList();

        // Scalars only, so no identity fix-up can mask a wrong-field $lookup.
        Assert.Equal(["ZR1|ZL1"], results);

        // "x.m.LeafId" declares LeafId on the mid, so localField must be scoped under the first hop's alias;
        // unprefixed "LeafId" matches nothing.
        var mql = spyLogger.GetLogMessageByEventId(MongoEventId.ExecutedMqlQuery);
        Assert.Contains("\"localField\" : \"MidKey\"", mql);
        Assert.Contains("\"localField\" : \"_lookup_NoNavMid.LeafId\"", mql);
        Assert.DoesNotContain("\"localField\" : \"LeafId\"", mql);
    }

#if !EF8 && !EF9
    // Left-outer route through the same-typed sibling shape (optional navigations, lowered to LeftJoin).
    // EF10-only: before EF10 Queryable.LeftJoin has no dispatch case, so optional reference Include never
    // reaches TranslateJoinCore on EF8/EF9.

    [Theory]
    [InlineData(MongoQueryProvider.Native)]
    [InlineData(MongoQueryProvider.DriverLinq)]
    public void Optional_two_same_typed_navigations_sibling_ThenIncludes_return_both_branches(MongoQueryProvider mode)
    {
        using var db = CreateOptionalAmbiguousContext(
            nameof(Optional_two_same_typed_navigations_sibling_ThenIncludes_return_both_branches), mode,
            out var spyLogger);

        var results = db.OptAmbRoots
            .Include(r => r.PrimaryMid).ThenInclude(m => m!.Leaf)
            .Include(r => r.SecondaryMid).ThenInclude(m => m!.Leaf)
            .ToList();

        Assert.Single(results);
        Assert.Equal("OAM1", results[0].PrimaryMid!.Label);
        Assert.Equal("OAM2", results[0].SecondaryMid!.Label);

        // Distinct leaves: a wrong intermediate reads "OB" instead of "OA" (or null). Row count can't
        // discriminate on the left-outer route, so the values are the signal.
        Assert.Equal("OA", results[0].PrimaryMid!.Leaf!.Label);
        Assert.Equal("OB", results[0].SecondaryMid!.Leaf!.Label);

        // Plus the MQL, against fix-up repairing a crossed pair and to pin the left-outer shape (no inner $match).
        var mql = spyLogger.GetLogMessageByEventId(MongoEventId.ExecutedMqlQuery);
        Assert.Contains("\"localField\" : \"_lookup_PrimaryMid.LeafId\"", mql);
        Assert.Contains("\"localField\" : \"_lookup_SecondaryMid.LeafId\"", mql);
        Assert.Contains("\"as\" : \"_lookup_Leaf\"", mql);
        Assert.Contains("\"as\" : \"_lookup_Leaf_1\"", mql);
        if (mode == MongoQueryProvider.DriverLinq)
        {
            Assert.Contains("\"preserveNullAndEmptyArrays\" : true", mql);
            Assert.DoesNotContain("\"preserveNullAndEmptyArrays\" : false", mql);
        }
        else
        {
            // Native lowers the single-match unwind to $set (left-outer) or $match + $set (inner).
            Assert.Contains("\"$set\" : { \"_lookup_Leaf_1\" : { \"$arrayElemAt\"", mql);
            Assert.DoesNotContain("\"$exists\" : true", mql);
        }
    }

    // Same optional model, one branch (the first same-typed navigation), on the left-outer route.
    [Theory]
    [InlineData(MongoQueryProvider.Native)]
    [InlineData(MongoQueryProvider.DriverLinq)]
    public void Optional_two_same_typed_navigations_single_branch_ThenInclude_returns_correct_rows(MongoQueryProvider mode)
    {
        using var db = CreateOptionalAmbiguousContext(
            nameof(Optional_two_same_typed_navigations_single_branch_ThenInclude_returns_correct_rows), mode);

        var results = db.OptAmbRoots
            .Include(r => r.PrimaryMid).ThenInclude(m => m!.Leaf)
            .ToList();

        Assert.Single(results);
        Assert.Equal("OAM1", results[0].PrimaryMid!.Label);

        // The other navigation reaches "OB", so a wrong prefix shows up as "OB" or null.
        Assert.NotNull(results[0].PrimaryMid!.Leaf);
        Assert.Equal("OA", results[0].PrimaryMid!.Leaf!.Label);
    }
#endif

    private DeepChainDbContext CreateContext(MongoQueryProvider mode, string name, ILoggerFactory? loggerFactory = null)
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var roots = TemporaryDatabaseFixtureBase.CreateCollectionName(name) + "R" + suffix;
        var mids = TemporaryDatabaseFixtureBase.CreateCollectionName(name) + "M" + suffix;
        var leaves = TemporaryDatabaseFixtureBase.CreateCollectionName(name) + "L" + suffix;
        var tips = TemporaryDatabaseFixtureBase.CreateCollectionName(name) + "T" + suffix;
        var nubs = TemporaryDatabaseFixtureBase.CreateCollectionName(name) + "N" + suffix;

        var nubIds = new[] { ObjectId.GenerateNewId(), ObjectId.GenerateNewId(), ObjectId.GenerateNewId() };
        var tipIds = new[] { ObjectId.GenerateNewId(), ObjectId.GenerateNewId(), ObjectId.GenerateNewId() };
        var leafIds = new[] { ObjectId.GenerateNewId(), ObjectId.GenerateNewId(), ObjectId.GenerateNewId() };
        var midIds = new[] { ObjectId.GenerateNewId(), ObjectId.GenerateNewId(), ObjectId.GenerateNewId() };

        database.MongoDatabase.GetCollection<Nub>(nubs).InsertMany(
        [
            new() { Id = nubIds[0], Label = "N1" },
            new() { Id = nubIds[1], Label = "N2" },
            new() { Id = nubIds[2], Label = "N3" },
        ]);
        database.MongoDatabase.GetCollection<Tip>(tips).InsertMany(
        [
            new() { Id = tipIds[0], Label = "T1", NubId = nubIds[0] },
            new() { Id = tipIds[1], Label = "T2", NubId = nubIds[1] },
            new() { Id = tipIds[2], Label = "T3", NubId = nubIds[2] },
        ]);
        database.MongoDatabase.GetCollection<Leaf>(leaves).InsertMany(
        [
            new() { Id = leafIds[0], Label = "L1", TipId = tipIds[0] },
            new() { Id = leafIds[1], Label = "L2", TipId = tipIds[1] },
            new() { Id = leafIds[2], Label = "L3", TipId = tipIds[2] },
        ]);
        database.MongoDatabase.GetCollection<Mid>(mids).InsertMany(
        [
            new() { Id = midIds[0], Label = "M1", LeafId = leafIds[0] },
            new() { Id = midIds[1], Label = "M2", LeafId = leafIds[1] },
            new() { Id = midIds[2], Label = "M3", LeafId = leafIds[2] },
        ]);
        database.MongoDatabase.GetCollection<Root>(roots).InsertMany(
        [
            new() { Id = ObjectId.GenerateNewId(), Name = "R1", MidId = midIds[0] },
            new() { Id = ObjectId.GenerateNewId(), Name = "R2", MidId = midIds[1] },
            new() { Id = ObjectId.GenerateNewId(), Name = "R3", MidId = midIds[2] },
        ]);

        return new DeepChainDbContext(database, roots, mids, leaves, tips, nubs, mode, loggerFactory);
    }

    private DeepChainDbContext CreateContext(MongoQueryProvider mode, string name, out SpyLoggerProvider spyLogger)
    {
        var (loggerFactory, provider) = SpyLoggerProvider.Create();
        spyLogger = provider;
        return CreateContext(mode, name, loggerFactory);
    }

    private AmbiguousChainDbContext CreateAmbiguousContext(
        string name, MongoQueryProvider mode, ILoggerFactory? loggerFactory = null)
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var roots = TemporaryDatabaseFixtureBase.CreateCollectionName(name) + "AR" + suffix;
        var mids = TemporaryDatabaseFixtureBase.CreateCollectionName(name) + "AM" + suffix;
        var leaves = TemporaryDatabaseFixtureBase.CreateCollectionName(name) + "AL" + suffix;

        // The mids reach different leaves so a wrong same-typed navigation returns the wrong label.
        var leafA = ObjectId.GenerateNewId();
        var leafB = ObjectId.GenerateNewId();
        var mid1 = ObjectId.GenerateNewId();
        var mid2 = ObjectId.GenerateNewId();

        database.MongoDatabase.GetCollection<AmbLeaf>(leaves).InsertMany(
        [
            new() { Id = leafA, Label = "A" },
            new() { Id = leafB, Label = "B" },
        ]);
        database.MongoDatabase.GetCollection<AmbMid>(mids).InsertMany(
        [
            new() { Id = mid1, Label = "AM1", LeafId = leafA },
            new() { Id = mid2, Label = "AM2", LeafId = leafB },
        ]);
        database.MongoDatabase.GetCollection<AmbRoot>(roots).InsertMany(
        [
            new() { Id = ObjectId.GenerateNewId(), Name = "AR1", PrimaryMidId = mid1, SecondaryMidId = mid2 },
        ]);

        return new AmbiguousChainDbContext(database, roots, mids, leaves, mode, loggerFactory);
    }

    private AmbiguousChainDbContext CreateAmbiguousContext(
        string name, MongoQueryProvider mode, out SpyLoggerProvider spyLogger)
    {
        var (loggerFactory, provider) = SpyLoggerProvider.Create();
        spyLogger = provider;
        return CreateAmbiguousContext(name, mode, loggerFactory);
    }

    private AltChainDbContext CreateAltContext(string name, out SpyLoggerProvider spyLogger)
    {
        var (loggerFactory, provider) = SpyLoggerProvider.Create();
        spyLogger = provider;

        var suffix = Guid.NewGuid().ToString("N")[..8];
        var roots = TemporaryDatabaseFixtureBase.CreateCollectionName(name) + "XR" + suffix;
        var mids = TemporaryDatabaseFixtureBase.CreateCollectionName(name) + "XM" + suffix;
        var leaves = TemporaryDatabaseFixtureBase.CreateCollectionName(name) + "XL" + suffix;
        var tips = TemporaryDatabaseFixtureBase.CreateCollectionName(name) + "XT" + suffix;

        var tipIds = new[] { ObjectId.GenerateNewId(), ObjectId.GenerateNewId() };
        var leafIds = new[] { ObjectId.GenerateNewId(), ObjectId.GenerateNewId() };
        var midIds = new[] { ObjectId.GenerateNewId(), ObjectId.GenerateNewId() };

        database.MongoDatabase.GetCollection<AltTip>(tips).InsertMany(
        [
            new() { Id = tipIds[0], Label = "AT1" },
            new() { Id = tipIds[1], Label = "AT2" },
        ]);
        database.MongoDatabase.GetCollection<AltLeaf>(leaves).InsertMany(
        [
            new() { Id = leafIds[0], Label = "XL1", TipId = tipIds[0] },
            new() { Id = leafIds[1], Label = "XL2", TipId = tipIds[1] },
        ]);
        database.MongoDatabase.GetCollection<AltMid>(mids).InsertMany(
        [
            new() { Id = midIds[0], Label = "XM1", NextId = leafIds[0] },
            new() { Id = midIds[1], Label = "XM2", NextId = leafIds[1] },
        ]);
        database.MongoDatabase.GetCollection<AltRoot>(roots).InsertMany(
        [
            new() { Id = ObjectId.GenerateNewId(), Name = "XR1", MidId = midIds[0] },
            new() { Id = ObjectId.GenerateNewId(), Name = "XR2", MidId = midIds[1] },
        ]);

        return new AltChainDbContext(database, roots, mids, leaves, tips, loggerFactory);
    }

    private NavlessChainDbContext CreateNavlessContext(string name, MongoQueryProvider mode, out SpyLoggerProvider spyLogger)
    {
        var (loggerFactory, provider) = SpyLoggerProvider.Create();
        spyLogger = provider;
        return CreateNavlessContext(name, mode, loggerFactory);
    }

    private NavlessChainDbContext CreateNavlessContext(
        string name, MongoQueryProvider mode, ILoggerFactory? loggerFactory = null)
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var roots = TemporaryDatabaseFixtureBase.CreateCollectionName(name) + "ZR" + suffix;
        var mids = TemporaryDatabaseFixtureBase.CreateCollectionName(name) + "ZM" + suffix;
        var leaves = TemporaryDatabaseFixtureBase.CreateCollectionName(name) + "ZL" + suffix;

        var leafId = ObjectId.GenerateNewId();
        var midId = ObjectId.GenerateNewId();

        database.MongoDatabase.GetCollection<NoNavLeaf>(leaves).InsertMany(
            [new() { Id = leafId, Label = "ZL1" }]);
        database.MongoDatabase.GetCollection<NoNavMid>(mids).InsertMany(
            [new() { Id = midId, Label = "ZM1", LeafId = leafId }]);
        database.MongoDatabase.GetCollection<NoNavRoot>(roots).InsertMany(
            [new() { Id = ObjectId.GenerateNewId(), Name = "ZR1", MidKey = midId }]);

        return new NavlessChainDbContext(database, roots, mids, leaves, mode, loggerFactory);
    }

    private OptionalChainDbContext CreateOptionalContext(string name, out SpyLoggerProvider spyLogger)
    {
        var (loggerFactory, provider) = SpyLoggerProvider.Create();
        spyLogger = provider;

        var suffix = Guid.NewGuid().ToString("N")[..8];
        var roots = TemporaryDatabaseFixtureBase.CreateCollectionName(name) + "OR" + suffix;
        var mids = TemporaryDatabaseFixtureBase.CreateCollectionName(name) + "OM" + suffix;
        var leaves = TemporaryDatabaseFixtureBase.CreateCollectionName(name) + "OL" + suffix;
        var tips = TemporaryDatabaseFixtureBase.CreateCollectionName(name) + "OT" + suffix;

        var tipIds = new[] { ObjectId.GenerateNewId(), ObjectId.GenerateNewId(), ObjectId.GenerateNewId() };
        var leafIds = new[] { ObjectId.GenerateNewId(), ObjectId.GenerateNewId(), ObjectId.GenerateNewId() };
        var midIds = new[] { ObjectId.GenerateNewId(), ObjectId.GenerateNewId(), ObjectId.GenerateNewId() };

        database.MongoDatabase.GetCollection<OptTip>(tips).InsertMany(
        [
            new() { Id = tipIds[0], Label = "OT1" },
            new() { Id = tipIds[1], Label = "OT2" },
            new() { Id = tipIds[2], Label = "OT3" },
        ]);
        database.MongoDatabase.GetCollection<OptLeaf>(leaves).InsertMany(
        [
            new() { Id = leafIds[0], Label = "OL1", TipId = tipIds[0] },
            new() { Id = leafIds[1], Label = "OL2", TipId = tipIds[1] },
            new() { Id = leafIds[2], Label = "OL3", TipId = tipIds[2] },
        ]);
        database.MongoDatabase.GetCollection<OptMid>(mids).InsertMany(
        [
            new() { Id = midIds[0], Label = "OM1", LeafId = leafIds[0] },
            new() { Id = midIds[1], Label = "OM2", LeafId = leafIds[1] },
            new() { Id = midIds[2], Label = "OM3", LeafId = leafIds[2] },
        ]);
        database.MongoDatabase.GetCollection<OptRoot>(roots).InsertMany(
        [
            new() { Id = ObjectId.GenerateNewId(), Name = "OR1", MidId = midIds[0] },
            new() { Id = ObjectId.GenerateNewId(), Name = "OR2", MidId = midIds[1] },
            new() { Id = ObjectId.GenerateNewId(), Name = "OR3", MidId = midIds[2] },
        ]);

        return new OptionalChainDbContext(database, roots, mids, leaves, tips, loggerFactory);
    }

#if !EF8 && !EF9
    // Optional (nullable-FK) navigations, lowered to Queryable.LeftJoin.
    private OptionalAmbiguousChainDbContext CreateOptionalAmbiguousContext(
        string name, MongoQueryProvider mode, out SpyLoggerProvider spyLogger)
    {
        var (loggerFactory, provider) = SpyLoggerProvider.Create();
        spyLogger = provider;
        return CreateOptionalAmbiguousContext(name, mode, loggerFactory);
    }

    private OptionalAmbiguousChainDbContext CreateOptionalAmbiguousContext(
        string name, MongoQueryProvider mode, ILoggerFactory? loggerFactory = null)
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var roots = TemporaryDatabaseFixtureBase.CreateCollectionName(name) + "OAR" + suffix;
        var mids = TemporaryDatabaseFixtureBase.CreateCollectionName(name) + "OAM" + suffix;
        var leaves = TemporaryDatabaseFixtureBase.CreateCollectionName(name) + "OAL" + suffix;

        var leafA = ObjectId.GenerateNewId();
        var leafB = ObjectId.GenerateNewId();
        var mid1 = ObjectId.GenerateNewId();
        var mid2 = ObjectId.GenerateNewId();

        database.MongoDatabase.GetCollection<OptAmbLeaf>(leaves).InsertMany(
        [
            new() { Id = leafA, Label = "OA" },
            new() { Id = leafB, Label = "OB" },
        ]);
        database.MongoDatabase.GetCollection<OptAmbMid>(mids).InsertMany(
        [
            new() { Id = mid1, Label = "OAM1", LeafId = leafA },
            new() { Id = mid2, Label = "OAM2", LeafId = leafB },
        ]);
        database.MongoDatabase.GetCollection<OptAmbRoot>(roots).InsertMany(
        [
            new() { Id = ObjectId.GenerateNewId(), Name = "OAR1", PrimaryMidId = mid1, SecondaryMidId = mid2 },
        ]);

        return new OptionalAmbiguousChainDbContext(database, roots, mids, leaves, mode, loggerFactory);
    }
#endif

    private class Nub
    {
        public ObjectId Id { get; set; }
        public string Label { get; set; } = "";
    }

    private class Tip
    {
        public ObjectId Id { get; set; }
        public string Label { get; set; } = "";
        public ObjectId NubId { get; set; }
        public Nub Nub { get; set; } = null!;
    }

    private class Leaf
    {
        public ObjectId Id { get; set; }
        public string Label { get; set; } = "";
        public ObjectId TipId { get; set; }
        public Tip Tip { get; set; } = null!;
    }

    private class Mid
    {
        public ObjectId Id { get; set; }
        public string Label { get; set; } = "";
        public ObjectId LeafId { get; set; }
        public Leaf Leaf { get; set; } = null!;
    }

    private class Root
    {
        public ObjectId Id { get; set; }

        // Not named after any intermediate FK: a collision would let a wrong-field $lookup match and fix-up
        // repair the graph, masking the defect.
        public string Name { get; set; } = "";
        public ObjectId MidId { get; set; }
        public Mid Mid { get; set; } = null!;
    }

    private class DeepChainDbContext : DbContext
    {
        private readonly string _roots;
        private readonly string _mids;
        private readonly string _leaves;
        private readonly string _tips;
        private readonly string _nubs;

        public DeepChainDbContext(
            TemporaryDatabaseFixture database, string roots, string mids, string leaves, string tips, string nubs,
            MongoQueryProvider mode, ILoggerFactory? loggerFactory)
            : base(Configure(database, mode, loggerFactory))
        {
            _roots = roots;
            _mids = mids;
            _leaves = leaves;
            _tips = tips;
            _nubs = nubs;
        }

        private static DbContextOptions<DeepChainDbContext> Configure(
            TemporaryDatabaseFixture database, MongoQueryProvider mode, ILoggerFactory? loggerFactory)
        {
            var builder = new DbContextOptionsBuilder<DeepChainDbContext>()
                .UseMongoDB(database.Client, database.MongoDatabase.DatabaseNamespace.DatabaseName,
                    b => b.UseQueryProvider(mode))
                .ReplaceService<IModelCacheKeyFactory, IgnoreCacheKeyFactory>()
                .ConfigureWarnings(x => x.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning));

            if (loggerFactory != null)
            {
                builder = builder.UseLoggerFactory(loggerFactory).EnableSensitiveDataLogging();
            }

            return builder.Options;
        }

        public DbSet<Root> Roots { get; set; } = null!;
        public DbSet<Mid> Mids { get; set; } = null!;
        public DbSet<Leaf> Leaves { get; set; } = null!;
        public DbSet<Tip> Tips { get; set; } = null!;
        public DbSet<Nub> Nubs { get; set; } = null!;

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            modelBuilder.Entity<Root>().ToCollection(_roots);
            modelBuilder.Entity<Root>().HasOne(r => r.Mid).WithMany().HasForeignKey(r => r.MidId);
            modelBuilder.Entity<Mid>().ToCollection(_mids);
            modelBuilder.Entity<Mid>().HasOne(m => m.Leaf).WithMany().HasForeignKey(m => m.LeafId);
            modelBuilder.Entity<Leaf>().ToCollection(_leaves);
            modelBuilder.Entity<Leaf>().HasOne(l => l.Tip).WithMany().HasForeignKey(l => l.TipId);
            modelBuilder.Entity<Tip>().ToCollection(_tips);
            modelBuilder.Entity<Tip>().HasOne(t => t.Nub).WithMany().HasForeignKey(t => t.NubId);
            modelBuilder.Entity<Nub>().ToCollection(_nubs);
        }

        private sealed class IgnoreCacheKeyFactory : IModelCacheKeyFactory
        {
            private static int _count;
            public object Create(DbContext context, bool designTime) => Interlocked.Increment(ref _count);
        }
    }

    private class OptTip
    {
        public ObjectId Id { get; set; }
        public string Label { get; set; } = "";
    }

    private class OptLeaf
    {
        public ObjectId Id { get; set; }
        public string Label { get; set; } = "";
        public ObjectId? TipId { get; set; }
        public OptTip? Tip { get; set; }
    }

    private class OptMid
    {
        public ObjectId Id { get; set; }
        public string Label { get; set; } = "";
        public ObjectId? LeafId { get; set; }
        public OptLeaf? Leaf { get; set; }
    }

    private class OptRoot
    {
        public ObjectId Id { get; set; }
        public string Name { get; set; } = "";
        public ObjectId? MidId { get; set; }
        public OptMid? Mid { get; set; }
    }

    private class OptionalChainDbContext : DbContext
    {
        private readonly string _roots;
        private readonly string _mids;
        private readonly string _leaves;
        private readonly string _tips;

        public OptionalChainDbContext(
            TemporaryDatabaseFixture database, string roots, string mids, string leaves, string tips,
            ILoggerFactory loggerFactory)
            : base(new DbContextOptionsBuilder<OptionalChainDbContext>()
                // The test asserts the native pipeline's MQL, so it does not follow the default query provider.
                .UseMongoDB(
                    database.Client, database.MongoDatabase.DatabaseNamespace.DatabaseName,
                    o => o.UseQueryProvider(MongoQueryProvider.Native))
                .ReplaceService<IModelCacheKeyFactory, IgnoreCacheKeyFactory>()
                .ConfigureWarnings(x => x.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning))
                .UseLoggerFactory(loggerFactory)
                .EnableSensitiveDataLogging()
                .Options)
        {
            _roots = roots;
            _mids = mids;
            _leaves = leaves;
            _tips = tips;
        }

        public DbSet<OptRoot> OptRoots { get; set; } = null!;
        public DbSet<OptMid> OptMids { get; set; } = null!;
        public DbSet<OptLeaf> OptLeaves { get; set; } = null!;
        public DbSet<OptTip> OptTips { get; set; } = null!;

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            modelBuilder.Entity<OptRoot>().ToCollection(_roots);
            modelBuilder.Entity<OptRoot>().HasOne(r => r.Mid).WithMany().HasForeignKey(r => r.MidId);
            modelBuilder.Entity<OptMid>().ToCollection(_mids);
            modelBuilder.Entity<OptMid>().HasOne(m => m.Leaf).WithMany().HasForeignKey(m => m.LeafId);
            modelBuilder.Entity<OptLeaf>().ToCollection(_leaves);
            modelBuilder.Entity<OptLeaf>().HasOne(l => l.Tip).WithMany().HasForeignKey(l => l.TipId);
            modelBuilder.Entity<OptTip>().ToCollection(_tips);
        }

        private sealed class IgnoreCacheKeyFactory : IModelCacheKeyFactory
        {
            private static int _count;
            public object Create(DbContext context, bool designTime) => Interlocked.Increment(ref _count);
        }
    }

    private class AmbLeaf
    {
        public ObjectId Id { get; set; }
        public string Label { get; set; } = "";
    }

    private class AmbMid
    {
        public ObjectId Id { get; set; }
        public string Label { get; set; } = "";
        public ObjectId LeafId { get; set; }
        public AmbLeaf Leaf { get; set; } = null!;
    }

    private class AmbRoot
    {
        public ObjectId Id { get; set; }
        public string Name { get; set; } = "";
        public ObjectId PrimaryMidId { get; set; }
        public AmbMid PrimaryMid { get; set; } = null!;
        public ObjectId SecondaryMidId { get; set; }
        public AmbMid SecondaryMid { get; set; } = null!;
    }

    private class AmbiguousChainDbContext : DbContext
    {
        private readonly string _roots;
        private readonly string _mids;
        private readonly string _leaves;

        public AmbiguousChainDbContext(
            TemporaryDatabaseFixture database, string roots, string mids, string leaves,
            MongoQueryProvider mode, ILoggerFactory? loggerFactory)
            : base(Configure(database, mode, loggerFactory))
        {
            _roots = roots;
            _mids = mids;
            _leaves = leaves;
        }

        private static DbContextOptions<AmbiguousChainDbContext> Configure(
            TemporaryDatabaseFixture database, MongoQueryProvider mode, ILoggerFactory? loggerFactory)
        {
            var builder = new DbContextOptionsBuilder<AmbiguousChainDbContext>()
                .UseMongoDB(database.Client, database.MongoDatabase.DatabaseNamespace.DatabaseName,
                    b => b.UseQueryProvider(mode))
                .ReplaceService<IModelCacheKeyFactory, IgnoreCacheKeyFactory>()
                .ConfigureWarnings(x => x.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning));

            if (loggerFactory != null)
            {
                builder = builder.UseLoggerFactory(loggerFactory).EnableSensitiveDataLogging();
            }

            return builder.Options;
        }

        public DbSet<AmbRoot> AmbRoots { get; set; } = null!;
        public DbSet<AmbMid> AmbMids { get; set; } = null!;
        public DbSet<AmbLeaf> AmbLeaves { get; set; } = null!;

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            modelBuilder.Entity<AmbRoot>().ToCollection(_roots);
            modelBuilder.Entity<AmbRoot>().HasOne(r => r.PrimaryMid).WithMany().HasForeignKey(r => r.PrimaryMidId);
            modelBuilder.Entity<AmbRoot>().HasOne(r => r.SecondaryMid).WithMany().HasForeignKey(r => r.SecondaryMidId);
            modelBuilder.Entity<AmbMid>().ToCollection(_mids);
            modelBuilder.Entity<AmbMid>().HasOne(m => m.Leaf).WithMany().HasForeignKey(m => m.LeafId);
            modelBuilder.Entity<AmbLeaf>().ToCollection(_leaves);
        }

        private sealed class IgnoreCacheKeyFactory : IModelCacheKeyFactory
        {
            private static int _count;
            public object Create(DbContext context, bool designTime) => Interlocked.Increment(ref _count);
        }
    }

#if !EF8 && !EF9
    private class OptAmbLeaf
    {
        public ObjectId Id { get; set; }
        public string Label { get; set; } = "";
    }

    private class OptAmbMid
    {
        public ObjectId Id { get; set; }
        public string Label { get; set; } = "";
        public ObjectId? LeafId { get; set; }
        public OptAmbLeaf? Leaf { get; set; }
    }

    private class OptAmbRoot
    {
        public ObjectId Id { get; set; }
        public string Name { get; set; } = "";
        public ObjectId? PrimaryMidId { get; set; }
        public OptAmbMid? PrimaryMid { get; set; }
        public ObjectId? SecondaryMidId { get; set; }
        public OptAmbMid? SecondaryMid { get; set; }
    }

    private class OptionalAmbiguousChainDbContext : DbContext
    {
        private readonly string _roots;
        private readonly string _mids;
        private readonly string _leaves;

        public OptionalAmbiguousChainDbContext(
            TemporaryDatabaseFixture database, string roots, string mids, string leaves, MongoQueryProvider mode,
            ILoggerFactory? loggerFactory)
            : base(Configure(database, mode, loggerFactory))
        {
            _roots = roots;
            _mids = mids;
            _leaves = leaves;
        }

        private static DbContextOptions<OptionalAmbiguousChainDbContext> Configure(
            TemporaryDatabaseFixture database, MongoQueryProvider mode, ILoggerFactory? loggerFactory)
        {
            var builder = new DbContextOptionsBuilder<OptionalAmbiguousChainDbContext>()
                .UseMongoDB(database.Client, database.MongoDatabase.DatabaseNamespace.DatabaseName,
                    b => b.UseQueryProvider(mode))
                .ReplaceService<IModelCacheKeyFactory, IgnoreCacheKeyFactory>()
                .ConfigureWarnings(x => x.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning));

            if (loggerFactory != null)
            {
                builder = builder.UseLoggerFactory(loggerFactory).EnableSensitiveDataLogging();
            }

            return builder.Options;
        }

        public DbSet<OptAmbRoot> OptAmbRoots { get; set; } = null!;
        public DbSet<OptAmbMid> OptAmbMids { get; set; } = null!;
        public DbSet<OptAmbLeaf> OptAmbLeaves { get; set; } = null!;

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            modelBuilder.Entity<OptAmbRoot>().ToCollection(_roots);
            modelBuilder.Entity<OptAmbRoot>().HasOne(r => r.PrimaryMid).WithMany().HasForeignKey(r => r.PrimaryMidId);
            modelBuilder.Entity<OptAmbRoot>().HasOne(r => r.SecondaryMid).WithMany()
                .HasForeignKey(r => r.SecondaryMidId);
            modelBuilder.Entity<OptAmbMid>().ToCollection(_mids);
            modelBuilder.Entity<OptAmbMid>().HasOne(m => m.Leaf).WithMany().HasForeignKey(m => m.LeafId);
            modelBuilder.Entity<OptAmbLeaf>().ToCollection(_leaves);
        }

        private sealed class IgnoreCacheKeyFactory : IModelCacheKeyFactory
        {
            private static int _count;
            public object Create(DbContext context, bool designTime) => Interlocked.Increment(ref _count);
        }
    }
#endif

    // Mid.Next is an AltLeaf, so a nav-name alias differs from a type-name alias.

    private class AltTip
    {
        public ObjectId Id { get; set; }
        public string Label { get; set; } = "";
    }

    private class AltLeaf
    {
        public ObjectId Id { get; set; }
        public string Label { get; set; } = "";
        public ObjectId TipId { get; set; }
        public AltTip Tip { get; set; } = null!;
    }

    private class AltMid
    {
        public ObjectId Id { get; set; }
        public string Label { get; set; } = "";
        public ObjectId NextId { get; set; }
        public AltLeaf Next { get; set; } = null!;
    }

    private class AltRoot
    {
        public ObjectId Id { get; set; }
        public string Name { get; set; } = "";
        public ObjectId MidId { get; set; }
        public AltMid Mid { get; set; } = null!;
    }

    private class AltChainDbContext : DbContext
    {
        private readonly string _roots;
        private readonly string _mids;
        private readonly string _leaves;
        private readonly string _tips;

        public AltChainDbContext(
            TemporaryDatabaseFixture database, string roots, string mids, string leaves, string tips,
            ILoggerFactory loggerFactory)
            : base(new DbContextOptionsBuilder<AltChainDbContext>()
                .UseMongoDB(database.Client, database.MongoDatabase.DatabaseNamespace.DatabaseName)
                .ReplaceService<IModelCacheKeyFactory, IgnoreCacheKeyFactory>()
                .ConfigureWarnings(x => x.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning))
                .UseLoggerFactory(loggerFactory)
                .EnableSensitiveDataLogging()
                .Options)
        {
            _roots = roots;
            _mids = mids;
            _leaves = leaves;
            _tips = tips;
        }

        public DbSet<AltRoot> AltRoots { get; set; } = null!;
        public DbSet<AltMid> AltMids { get; set; } = null!;
        public DbSet<AltLeaf> AltLeaves { get; set; } = null!;
        public DbSet<AltTip> AltTips { get; set; } = null!;

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            modelBuilder.Entity<AltRoot>().ToCollection(_roots);
            modelBuilder.Entity<AltRoot>().HasOne(r => r.Mid).WithMany().HasForeignKey(r => r.MidId);
            modelBuilder.Entity<AltMid>().ToCollection(_mids);
            modelBuilder.Entity<AltMid>().HasOne(m => m.Next).WithMany().HasForeignKey(m => m.NextId);
            modelBuilder.Entity<AltLeaf>().ToCollection(_leaves);
            modelBuilder.Entity<AltLeaf>().HasOne(l => l.Tip).WithMany().HasForeignKey(l => l.TipId);
            modelBuilder.Entity<AltTip>().ToCollection(_tips);
        }

        private sealed class IgnoreCacheKeyFactory : IModelCacheKeyFactory
        {
            private static int _count;
            public object Create(DbContext context, bool designTime) => Interlocked.Increment(ref _count);
        }
    }

    // The root has an FK property but no navigation to the mid.

    private class NoNavLeaf
    {
        public ObjectId Id { get; set; }
        public string Label { get; set; } = "";
    }

    private class NoNavMid
    {
        public ObjectId Id { get; set; }
        public string Label { get; set; } = "";
        public ObjectId LeafId { get; set; }
        public NoNavLeaf Leaf { get; set; } = null!;
    }

    private class NoNavRoot
    {
        public ObjectId Id { get; set; }
        public string Name { get; set; } = "";
        public ObjectId MidKey { get; set; }
    }

    private class NavlessChainDbContext : DbContext
    {
        private readonly string _roots;
        private readonly string _mids;
        private readonly string _leaves;

        public NavlessChainDbContext(
            TemporaryDatabaseFixture database, string roots, string mids, string leaves, MongoQueryProvider mode,
            ILoggerFactory? loggerFactory)
            : base(Configure(database, mode, loggerFactory))
        {
            _roots = roots;
            _mids = mids;
            _leaves = leaves;
        }

        private static DbContextOptions<NavlessChainDbContext> Configure(
            TemporaryDatabaseFixture database, MongoQueryProvider mode, ILoggerFactory? loggerFactory)
        {
            var builder = new DbContextOptionsBuilder<NavlessChainDbContext>()
                .UseMongoDB(database.Client, database.MongoDatabase.DatabaseNamespace.DatabaseName,
                    b => b.UseQueryProvider(mode))
                .ReplaceService<IModelCacheKeyFactory, IgnoreCacheKeyFactory>()
                .ConfigureWarnings(x => x.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning));

            if (loggerFactory != null)
            {
                builder = builder.UseLoggerFactory(loggerFactory).EnableSensitiveDataLogging();
            }

            return builder.Options;
        }

        public DbSet<NoNavRoot> NoNavRoots { get; set; } = null!;
        public DbSet<NoNavMid> NoNavMids { get; set; } = null!;
        public DbSet<NoNavLeaf> NoNavLeaves { get; set; } = null!;

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            modelBuilder.Entity<NoNavRoot>().ToCollection(_roots);
            modelBuilder.Entity<NoNavMid>().ToCollection(_mids);
            modelBuilder.Entity<NoNavMid>().HasOne(m => m.Leaf).WithMany().HasForeignKey(m => m.LeafId);
            modelBuilder.Entity<NoNavLeaf>().ToCollection(_leaves);
        }

        private sealed class IgnoreCacheKeyFactory : IModelCacheKeyFactory
        {
            private static int _count;
            public object Create(DbContext context, bool designTime) => Interlocked.Increment(ref _count);
        }
    }
}
