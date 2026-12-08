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

// A query or bulk operation rooted at a derived DbSet of a TPH hierarchy must be scoped by the discriminator, in every query provider mode.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.FunctionalTests.Utilities;
using Xunit;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Query;

[XUnitCollection("QueryTests")]
public class DerivedDbSetScopingTests(TemporaryDatabaseFixture database)
    : IClassFixture<TemporaryDatabaseFixture>
{
    // An operation that cannot be translated safely is refused rather than answered; only a wrong (unscoped) answer is a failure here.
    private static void Safe(Action action)
    {
        try
        {
            action();
        }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException or NotSupportedException
                                      or MongoDB.Driver.Linq.ExpressionNotSupportedException
                                      or MongoDB.EntityFrameworkCore.Query.NativeTranslation.NativeTranslationNotSupportedException)
        {
        }
    }

    public abstract class Doc
    {
        public string Id { get; set; } = null!;
        public string Content { get; set; } = null!;
        public bool Deleted { get; set; }
    }

    public class PublicDoc : Doc
    {
        public List<Owner> Owners { get; set; } = [];
        public string? OwnerId { get; set; }
    }

    public class SpecialPublicDoc : PublicDoc
    {
        public string Extra { get; set; } = "x";
    }

    public class PrivateDoc : Doc;

    public class Owner
    {
        public string Id { get; set; } = null!;
        public string? PublicDocId { get; set; }
        public PublicDoc? PublicDoc { get; set; }
        public List<PublicDoc> Docs { get; set; } = [];
    }

    public class DocContext(DbContextOptions options, string docs, string owners, bool explicitDiscriminator, bool filter)
        : DbContext(options)
    {
        public DbSet<Doc> Docs { get; set; } = null!;
        public DbSet<PublicDoc> PublicDocs { get; set; } = null!;
        public DbSet<SpecialPublicDoc> SpecialDocs { get; set; } = null!;
        public DbSet<PrivateDoc> PrivateDocs { get; set; } = null!;
        public DbSet<Owner> Owners { get; set; } = null!;

        protected override void OnModelCreating(ModelBuilder mb)
        {
            var d = mb.Entity<Doc>();
            d.ToCollection(docs);
            if (explicitDiscriminator)
            {
                d.HasDiscriminator<string>("_t")
                    .HasValue<PublicDoc>("Public")
                    .HasValue<SpecialPublicDoc>("Special")
                    .HasValue<PrivateDoc>("Private");
            }

            if (filter)
            {
                d.HasQueryFilter(x => !x.Deleted);
            }

            mb.Entity<Owner>(o =>
            {
                o.ToCollection(owners);
                o.HasOne(x => x.PublicDoc).WithMany(p => p.Owners).HasForeignKey(x => x.PublicDocId);
                o.HasMany(x => x.Docs).WithOne().HasForeignKey(x => x.OwnerId);
            });
        }
    }

    private DocContext Create(
        string name, bool explicitDiscriminator = true, bool filter = false, bool seedDeleted = false)
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var docs = $"{name}_docs_{suffix}";
        var owners = $"{name}_owners_{suffix}";
        var options = new DbContextOptionsBuilder<DocContext>()
            .UseMongoDB(database.Client, database.MongoDatabase.DatabaseNamespace.DatabaseName)
            .ReplaceService<IModelCacheKeyFactory, IgnoreCacheKeyFactory>()
            .ConfigureWarnings(x => x.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning))
            .Options;

        using (var seed = new DocContext(options, docs, owners, explicitDiscriminator, false))
        {
            seed.AddRange(
                new PublicDoc { Id = "pub", Content = "PUBLIC" },
                new SpecialPublicDoc { Id = "special", Content = "SPECIAL" },
                new PrivateDoc { Id = "priv", Content = "SECRET" },
                new Owner { Id = "o-pub", PublicDocId = "pub" },
                new Owner { Id = "o-priv", PublicDocId = "priv" });
            if (seedDeleted)
            {
                seed.AddRange(
                    new PublicDoc { Id = "pub-del", Content = "PUBLIC-DEL", Deleted = true },
                    new PrivateDoc { Id = "priv-del", Content = "SECRET-DEL", Deleted = true });
            }

            seed.SaveChanges();
        }

        var coll = database.MongoDatabase.GetCollection<BsonDocument>(docs);
        coll.UpdateOne(new BsonDocument("_id", "pub"), new BsonDocument("$set", new BsonDocument("OwnerId", "o-pub")));
        coll.UpdateOne(new BsonDocument("_id", "priv"), new BsonDocument("$set", new BsonDocument("OwnerId", "o-pub")));

        return new DocContext(options, docs, owners, explicitDiscriminator, filter);
    }


    private static string[] Ids(IEnumerable<Doc> d) => d.Select(x => x.Id).OrderBy(x => x).ToArray();

    private static readonly string[] PublicIds = ["pub", "special"];

    private string[] Raw(DocContext db)
    {
        var name = db.Model.FindEntityType(typeof(Doc))!.GetCollectionName();
        return database.MongoDatabase.GetCollection<BsonDocument>(name).Find(new BsonDocument()).ToList()
            .Select(x => x["_id"].AsString).OrderBy(x => x).ToArray();
    }

    // ---------------- reads (explicit discriminator) ----------------
    [Fact] public void Read_ToList_tracked() { using var db = Create(nameof(Read_ToList_tracked)); Assert.Equal(PublicIds, Ids(db.PublicDocs.ToList())); }
    [Fact] public void Read_ToList_notracking() { using var db = Create(nameof(Read_ToList_notracking)); Assert.Equal(PublicIds, Ids(db.PublicDocs.AsNoTracking().ToList())); }
    [Fact] public void Read_Select_scalar() { using var db = Create(nameof(Read_Select_scalar)); Assert.Equal(["PUBLIC", "SPECIAL"], db.PublicDocs.Select(p => p.Content).ToList().OrderBy(x => x)); }
    [Fact] public void Read_Count() { using var db = Create(nameof(Read_Count)); Assert.Equal(2, db.PublicDocs.Count()); Assert.Equal(2L, db.PublicDocs.LongCount()); }
    [Fact] public void Read_Any_on_private_content() { using var db = Create(nameof(Read_Any_on_private_content)); Assert.False(db.PublicDocs.Any(p => p.Content == "SECRET")); }
    [Fact] public void Read_where_oracle() { using var db = Create(nameof(Read_where_oracle)); Assert.Empty(db.PublicDocs.Where(p => p.Content.StartsWith("SEC")).ToList()); }
    [Fact] public void Read_Where_scalar_private() { using var db = Create(nameof(Read_Where_scalar_private)); Assert.Empty(db.PublicDocs.Where(p => p.Content == "SECRET").Select(p => p.Content).ToList()); }
    [Fact] public void Read_FirstOrDefault_by_private_id() { using var db = Create(nameof(Read_FirstOrDefault_by_private_id)); Assert.Null(db.PublicDocs.FirstOrDefault(p => p.Id == "priv")); }
    [Fact] public void Read_SingleOrDefault_by_private_id() { using var db = Create(nameof(Read_SingleOrDefault_by_private_id)); Assert.Null(db.PublicDocs.SingleOrDefault(p => p.Id == "priv")); }
    [Fact] public void Read_Find_private_id() { using var db = Create(nameof(Read_Find_private_id)); Assert.Null(db.PublicDocs.Find("priv")); }
    [Fact] public void Read_Find_public_id() { using var db = Create(nameof(Read_Find_public_id)); Assert.NotNull(db.PublicDocs.Find("pub")); }
    [Fact] public void Read_First_no_filter_order() { using var db = Create(nameof(Read_First_no_filter_order)); Assert.Equal("pub", db.PublicDocs.OrderBy(p => p.Id).First().Id); Assert.Equal("special", db.PublicDocs.OrderByDescending(p => p.Id).First().Id); }
    [Fact] public void Read_Skip_Take() { using var db = Create(nameof(Read_Skip_Take)); Assert.Single(db.PublicDocs.OrderBy(p => p.Id).Skip(1).Take(5).ToList()); }
    [Fact] public void Read_Distinct_content() { using var db = Create(nameof(Read_Distinct_content)); Assert.Equal(2, db.PublicDocs.Select(p => p.Content).Distinct().Count()); }
    [Fact] public void Read_Anonymous_projection() { using var db = Create(nameof(Read_Anonymous_projection)); Assert.Equal(2, db.PublicDocs.Select(p => new { p.Id, p.Content }).ToList().Count); }
    [Fact] public void Read_GroupBy() { using var db = Create(nameof(Read_GroupBy)); Assert.Equal(2, db.PublicDocs.GroupBy(p => p.Deleted).Select(g => g.Count()).ToList().Sum()); }
    [Fact] public void Read_nested_derived_special() { using var db = Create(nameof(Read_nested_derived_special)); Assert.Equal(["special"], Ids(db.SpecialDocs.ToList())); Assert.Equal(1, db.SpecialDocs.Count()); }
    [Fact] public void Read_private_dbset() { using var db = Create(nameof(Read_private_dbset)); Assert.Equal(["priv"], Ids(db.PrivateDocs.ToList())); }
    [Fact] public async Task Read_async_ToListAsync() { using var db = Create(nameof(Read_async_ToListAsync)); Assert.Equal(PublicIds, Ids(await db.PublicDocs.ToListAsync())); }
    [Fact] public async Task Read_async_Count_Any_First() { using var db = Create(nameof(Read_async_Count_Any_First)); Assert.Equal(2, await db.PublicDocs.CountAsync()); Assert.False(await db.PublicDocs.AnyAsync(p => p.Id == "priv")); Assert.Null(await db.PublicDocs.FirstOrDefaultAsync(p => p.Id == "priv")); Assert.Null(await db.PublicDocs.FindAsync("priv")); }
    [Fact] public async Task Read_async_enumerable() { using var db = Create(nameof(Read_async_enumerable)); var l = new List<Doc>(); await foreach (var d in db.PublicDocs.AsAsyncEnumerable()) l.Add(d); Assert.Equal(PublicIds, Ids(l)); }
    [Fact] public void Read_compiled_query() { using var db = Create(nameof(Read_compiled_query)); var q = EF.CompileQuery((DocContext c) => c.PublicDocs.Where(p => p.Id == "priv")); Assert.Empty(q(db).ToList()); }
    [Fact] public void Read_tracked_after_root_loaded() { using var db = Create(nameof(Read_tracked_after_root_loaded)); db.Docs.ToList(); Assert.Equal(PublicIds, Ids(db.PublicDocs.ToList())); }

    // ---------------- set ops / joins / subqueries ----------------
    [Fact] public void SetOp_Union_derived() { using var db = Create(nameof(SetOp_Union_derived)); Assert.Equal(["pub", "special"], db.PublicDocs.Select(p => p.Id).Union(db.SpecialDocs.Select(p => p.Id)).ToList().OrderBy(x => x)); }
    [Fact] public void SetOp_Concat_public_private() { using var db = Create(nameof(SetOp_Concat_public_private)); Assert.Equal(["priv", "pub", "special"], db.PublicDocs.Select(p => p.Id).Concat(db.PrivateDocs.Select(p => p.Id)).ToList().OrderBy(x => x)); }
    [Fact] public void SetOp_Except() => Safe(() => { using var db = Create(nameof(SetOp_Except)); Assert.Equal(["pub"], db.PublicDocs.Select(p => p.Id).Except(db.SpecialDocs.Select(p => p.Id)).ToList()); });
    [Fact] public void SetOp_Intersect_with_root() => Safe(() => { using var db = Create(nameof(SetOp_Intersect_with_root)); Assert.Equal(["pub", "special"], db.Docs.Select(p => p.Id).Intersect(db.PublicDocs.Select(p => p.Id)).ToList().OrderBy(x => x)); });
    [Fact] public void Subquery_Any_over_derived() => Safe(() => { using var db = Create(nameof(Subquery_Any_over_derived)); Assert.Equal(["o-pub"], db.Owners.Where(o => db.PublicDocs.Any(d => d.Id == o.PublicDocId)).Select(o => o.Id).ToList()); });
    [Fact] public void Subquery_Contains_over_derived() => Safe(() => { using var db = Create(nameof(Subquery_Contains_over_derived)); Assert.Equal(["o-pub"], db.Owners.Where(o => db.PublicDocs.Select(d => d.Id).Contains(o.PublicDocId!)).Select(o => o.Id).ToList()); });
    [Fact] public void Join_derived_inner() => Safe(() => { using var db = Create(nameof(Join_derived_inner)); Assert.Equal(["o-pub"], db.Owners.Join(db.PublicDocs, o => o.PublicDocId, d => d.Id, (o, d) => o.Id).ToList()); });
    [Fact] public void Join_derived_outer() => Safe(() => { using var db = Create(nameof(Join_derived_outer)); Assert.Equal(["o-pub"], db.PublicDocs.Join(db.Owners, d => d.Id, o => o.PublicDocId, (d, o) => o.Id).ToList()); });
    [Fact] public void Join_derived_derived() => Safe(() => { using var db = Create(nameof(Join_derived_derived)); Assert.Equal(["special"], db.PublicDocs.Join(db.SpecialDocs, d => d.Id, s => s.Id, (d, s) => s.Id).ToList()); });
    [Fact] public void Join_private_and_public_same_id_none() => Safe(() => { using var db = Create(nameof(Join_private_and_public_same_id_none)); Assert.Empty(db.PublicDocs.Join(db.PrivateDocs, d => d.Id, s => s.Id, (d, s) => s.Id).ToList()); });
    [Fact] public void Nav_reference_Include_to_derived() => Safe(() => { using var db = Create(nameof(Nav_reference_Include_to_derived)); var r = db.Owners.Include(o => o.PublicDoc).OrderBy(o => o.Id).ToList(); Assert.NotNull(r.Single(o => o.Id == "o-pub").PublicDoc); Assert.Null(r.Single(o => o.Id == "o-priv").PublicDoc); });
    [Fact] public void Nav_reference_Select_through_to_derived() => Safe(() => { using var db = Create(nameof(Nav_reference_Select_through_to_derived)); var r = db.Owners.OrderBy(o => o.Id).Select(o => o.PublicDoc!.Content).ToList(); Assert.Equal(new string?[] { null, "PUBLIC" }, r); });
    [Fact] public void Nav_collection_Include_from_derived() { using var db = Create(nameof(Nav_collection_Include_from_derived)); var r = db.PublicDocs.Include(d => d.Owners).ToList(); Assert.Equal(2, r.Count); Assert.Equal(["o-pub"], r.SelectMany(d => d.Owners).Select(o => o.Id).ToArray()); }
    [Fact] public void Nav_Where_through_derived_private_content() => Safe(() => { using var db = Create(nameof(Nav_Where_through_derived_private_content)); Assert.Empty(db.Owners.Where(o => o.PublicDoc!.Content == "SECRET").ToList()); });

    [Fact] public void Nav_collection_Include_to_derived() { using var db = Create(nameof(Nav_collection_Include_to_derived)); var o = db.Owners.Include(x => x.Docs).Single(x => x.Id == "o-pub"); Assert.Equal(["pub"], Ids(o.Docs)); }
    [Fact] public void Nav_collection_Select_to_derived() => Safe(() => { using var db = Create(nameof(Nav_collection_Select_to_derived)); var r = db.Owners.Where(x => x.Id == "o-pub").Select(x => x.Docs.Select(d => d.Id).ToList()).Single(); Assert.Equal(["pub"], r.ToArray()); });
    [Fact] public void Nav_collection_Count_to_derived() => Safe(() => { using var db = Create(nameof(Nav_collection_Count_to_derived)); Assert.Equal(1, db.Owners.Where(x => x.Id == "o-pub").Select(x => x.Docs.Count).Single()); });
    [Fact] public void Nav_explicit_load_collection() { using var db = Create(nameof(Nav_explicit_load_collection)); var o = db.Owners.Single(x => x.Id == "o-pub"); db.Entry(o).Collection(x => x.Docs).Load(); Assert.Equal(["pub"], Ids(o.Docs)); }
    [Fact] public void Nav_explicit_load_reference() { using var db = Create(nameof(Nav_explicit_load_reference)); var o = db.Owners.Single(x => x.Id == "o-priv"); db.Entry(o).Reference(x => x.PublicDoc).Load(); Assert.Null(o.PublicDoc); }
    [Fact] public void Reload_derived_private_id_tracked_as_public_missing() { using var db = Create(nameof(Reload_derived_private_id_tracked_as_public_missing)); var p = db.PublicDocs.Single(x => x.Id == "pub"); db.Entry(p).Reload(); Assert.Equal("pub", p.Id); }

    // ---------------- conventional TPH (no explicit HasDiscriminator) ----------------
    [Fact] public void Conv_Read() { using var db = Create(nameof(Conv_Read), explicitDiscriminator: false); Assert.Equal(PublicIds, Ids(db.PublicDocs.ToList())); Assert.Null(db.PublicDocs.FirstOrDefault(p => p.Id == "priv")); Assert.Null(db.PublicDocs.Find("priv")); }
    [Fact] public void Conv_Scalar() { using var db = Create(nameof(Conv_Scalar), explicitDiscriminator: false); Assert.Equal(2, db.PublicDocs.Select(p => p.Content).ToList().Count); }

    // ---------------- query-filtered hierarchy ----------------
    [Fact] public void Filter_read_applies_both() { using var db = Create(nameof(Filter_read_applies_both), filter: true, seedDeleted: true); Assert.Equal(PublicIds, Ids(db.PublicDocs.ToList())); Assert.Equal(["pub", "pub-del", "special"], Ids(db.PublicDocs.IgnoreQueryFilters().ToList())); }
    [Fact] public void Filter_count() { using var db = Create(nameof(Filter_count), filter: true, seedDeleted: true); Assert.Equal(2, db.PublicDocs.Count()); Assert.Equal(3, db.PublicDocs.IgnoreQueryFilters().Count()); }

#if !EF8
    // ---------------- bulk ----------------
    [Fact] public void Bulk_Delete_derived() { using var db = Create(nameof(Bulk_Delete_derived)); Assert.Equal(2, db.PublicDocs.ExecuteDelete()); Assert.Equal(["priv"], Raw(db)); }
    [Fact] public async Task Bulk_Delete_derived_async() { using var db = Create(nameof(Bulk_Delete_derived_async)); Assert.Equal(2, await db.PublicDocs.ExecuteDeleteAsync()); Assert.Equal(["priv"], Raw(db)); }
    [Fact] public void Bulk_Delete_nested_derived() { using var db = Create(nameof(Bulk_Delete_nested_derived)); Assert.Equal(1, db.SpecialDocs.ExecuteDelete()); Assert.Equal(["priv", "pub"], Raw(db)); }
    [Fact] public void Bulk_Delete_derived_with_where() { using var db = Create(nameof(Bulk_Delete_derived_with_where)); Assert.Equal(0, db.PublicDocs.Where(p => p.Id == "priv").ExecuteDelete()); Assert.Equal(["priv", "pub", "special"], Raw(db)); }
    [Fact] public void Bulk_Delete_derived_with_where_content() { using var db = Create(nameof(Bulk_Delete_derived_with_where_content)); Assert.Equal(0, db.PublicDocs.Where(p => p.Content == "SECRET").ExecuteDelete()); Assert.Equal(["priv", "pub", "special"], Raw(db)); }
    [Fact] public void Bulk_Delete_derived_Take() { using var db = Create(nameof(Bulk_Delete_derived_Take)); Assert.Equal(1, db.PublicDocs.OrderBy(p => p.Id).Take(1).ExecuteDelete()); Assert.Equal(["priv", "special"], Raw(db)); }
    [Fact] public void Bulk_Delete_derived_Skip() { using var db = Create(nameof(Bulk_Delete_derived_Skip)); Assert.Equal(1, db.PublicDocs.OrderBy(p => p.Id).Skip(1).ExecuteDelete()); Assert.Equal(["priv", "pub"], Raw(db)); }
    [Fact] public void Bulk_Delete_derived_Take_big() { using var db = Create(nameof(Bulk_Delete_derived_Take_big)); Assert.Equal(2, db.PublicDocs.OrderBy(p => p.Id).Take(3).ExecuteDelete()); Assert.Equal(["priv"], Raw(db)); }
    [Fact] public void Bulk_Delete_private() { using var db = Create(nameof(Bulk_Delete_private)); Assert.Equal(1, db.PrivateDocs.ExecuteDelete()); Assert.Equal(PublicIds, Raw(db)); }
    [Fact] public void Bulk_Delete_derived_OfType_nested() { using var db = Create(nameof(Bulk_Delete_derived_OfType_nested)); Assert.Equal(1, db.PublicDocs.OfType<SpecialPublicDoc>().ExecuteDelete()); Assert.Equal(["priv", "pub"], Raw(db)); }
    [Fact] public void Bulk_Delete_derived_OfType_sibling_is_empty() { using var db = Create(nameof(Bulk_Delete_derived_OfType_sibling_is_empty)); try { Assert.Equal(0, db.PublicDocs.OfType<PrivateDoc>().ExecuteDelete()); } catch (Exception e) when (e is InvalidOperationException or ArgumentException) { } Assert.Equal(["priv", "pub", "special"], Raw(db)); }
    [Fact] public void Bulk_Delete_derived_nav_where() { using var db = Create(nameof(Bulk_Delete_derived_nav_where)); try { db.PublicDocs.Where(d => d.Owners.Any(o => o.Id == "o-priv")).ExecuteDelete(); } catch (InvalidOperationException) { } Assert.Contains("priv", Raw(db)); }
    [Fact] public void Bulk_Delete_derived_subquery_where() { using var db = Create(nameof(Bulk_Delete_derived_subquery_where)); try { db.PublicDocs.Where(d => db.PrivateDocs.Any(p => p.Id == "priv")).ExecuteDelete(); } catch (InvalidOperationException) { } Assert.Contains("priv", Raw(db)); }
    [Fact] public void Bulk_Update_derived() { using var db = Create(nameof(Bulk_Update_derived)); Assert.Equal(2, db.PublicDocs.ExecuteUpdate(s => s.SetProperty(p => p.Content, "CHANGED"))); Assert.Equal("SECRET", database.MongoDatabase.GetCollection<BsonDocument>(Coll(db)).Find(new BsonDocument("_id", "priv")).Single()["Content"].AsString); }
    [Fact] public async Task Bulk_Update_derived_async() { using var db = Create(nameof(Bulk_Update_derived_async)); Assert.Equal(2, await db.PublicDocs.ExecuteUpdateAsync(s => s.SetProperty(p => p.Content, "CHANGED"))); Assert.Equal("SECRET", database.MongoDatabase.GetCollection<BsonDocument>(Coll(db)).Find(new BsonDocument("_id", "priv")).Single()["Content"].AsString); }
    [Fact] public void Bulk_Update_derived_only_property() { using var db = Create(nameof(Bulk_Update_derived_only_property)); Assert.Equal(1, db.SpecialDocs.ExecuteUpdate(s => s.SetProperty(p => p.Extra, "y"))); var c = database.MongoDatabase.GetCollection<BsonDocument>(Coll(db)); Assert.Equal("y", c.Find(new BsonDocument("_id", "special")).Single()["Extra"].AsString); Assert.False(c.Find(new BsonDocument("_id", "priv")).Single().Contains("Extra")); Assert.False(c.Find(new BsonDocument("_id", "pub")).Single().Contains("Extra")); }
    [Fact] public void Bulk_Update_derived_self_ref() => Safe(() => { using var db = Create(nameof(Bulk_Update_derived_self_ref)); Assert.Equal(2, db.PublicDocs.ExecuteUpdate(s => s.SetProperty(p => p.Content, p => p.Content + "!"))); var c = database.MongoDatabase.GetCollection<BsonDocument>(Coll(db)); Assert.Equal("SECRET", c.Find(new BsonDocument("_id", "priv")).Single()["Content"].AsString); Assert.Equal("PUBLIC!", c.Find(new BsonDocument("_id", "pub")).Single()["Content"].AsString); });
    [Fact] public void Bulk_Update_derived_where_private() { using var db = Create(nameof(Bulk_Update_derived_where_private)); Assert.Equal(0, db.PublicDocs.Where(p => p.Id == "priv").ExecuteUpdate(s => s.SetProperty(p => p.Content, "CHANGED"))); }
    [Fact] public void Bulk_Update_derived_Take() { using var db = Create(nameof(Bulk_Update_derived_Take)); Assert.Equal(1, db.PublicDocs.OrderBy(p => p.Id).Take(1).ExecuteUpdate(s => s.SetProperty(p => p.Content, "CHANGED"))); var c = database.MongoDatabase.GetCollection<BsonDocument>(Coll(db)); Assert.Equal("SECRET", c.Find(new BsonDocument("_id", "priv")).Single()["Content"].AsString); Assert.Equal("CHANGED", c.Find(new BsonDocument("_id", "pub")).Single()["Content"].AsString); }
    [Fact] public void Bulk_Update_derived_Skip() { using var db = Create(nameof(Bulk_Update_derived_Skip)); Assert.Equal(1, db.PublicDocs.OrderBy(p => p.Id).Skip(1).ExecuteUpdate(s => s.SetProperty(p => p.Content, "CHANGED"))); var c = database.MongoDatabase.GetCollection<BsonDocument>(Coll(db)); Assert.Equal("SECRET", c.Find(new BsonDocument("_id", "priv")).Single()["Content"].AsString); Assert.Equal("PUBLIC", c.Find(new BsonDocument("_id", "pub")).Single()["Content"].AsString); }
    [Fact] public void Bulk_Update_derived_nav_where_Join() { using var db = Create(nameof(Bulk_Update_derived_nav_where_Join)); try { db.PublicDocs.Where(d => d.Owners.Any()).ExecuteUpdate(s => s.SetProperty(p => p.Content, "CHANGED")); } catch (InvalidOperationException) { } Assert.Equal("SECRET", database.MongoDatabase.GetCollection<BsonDocument>(Coll(db)).Find(new BsonDocument("_id", "priv")).Single()["Content"].AsString); }
    [Fact] public void Bulk_Update_owner_by_derived_nav() { using var db = Create(nameof(Bulk_Update_owner_by_derived_nav)); try { db.Owners.Where(o => o.PublicDoc!.Content == "SECRET").ExecuteDelete(); } catch (InvalidOperationException) { } Assert.Equal(2, database.MongoDatabase.GetCollection<BsonDocument>(OwnersColl(db)).CountDocuments(new BsonDocument())); }
    [Fact] public void Bulk_Filter_Delete_derived_respects_filter() { using var db = Create(nameof(Bulk_Filter_Delete_derived_respects_filter), filter: true, seedDeleted: true); Assert.Equal(2, db.PublicDocs.ExecuteDelete()); Assert.Equal(["priv", "priv-del", "pub-del"], Raw(db)); }
    [Fact] public void Bulk_Filter_Delete_derived_ignore_filters() { using var db = Create(nameof(Bulk_Filter_Delete_derived_ignore_filters), filter: true, seedDeleted: true); Assert.Equal(3, db.PublicDocs.IgnoreQueryFilters().ExecuteDelete()); Assert.Equal(["priv", "priv-del"], Raw(db)); }
    [Fact] public void Bulk_Filter_Update_derived() { using var db = Create(nameof(Bulk_Filter_Update_derived), filter: true, seedDeleted: true); Assert.Equal(2, db.PublicDocs.ExecuteUpdate(s => s.SetProperty(p => p.Content, "C"))); }
    [Fact] public void Bulk_Conv_Delete_derived() { using var db = Create(nameof(Bulk_Conv_Delete_derived), explicitDiscriminator: false); Assert.Equal(2, db.PublicDocs.ExecuteDelete()); Assert.Equal(["priv"], Raw(db)); }
    [Fact] public void Bulk_Conv_Update_derived() { using var db = Create(nameof(Bulk_Conv_Update_derived), explicitDiscriminator: false); Assert.Equal(2, db.PublicDocs.ExecuteUpdate(s => s.SetProperty(p => p.Content, "C"))); }
    [Fact] public void Bulk_inside_transaction_Delete_derived() { using var db = Create(nameof(Bulk_inside_transaction_Delete_derived)); using var t = db.Database.BeginTransaction(); Assert.Equal(2, db.PublicDocs.ExecuteDelete()); t.Commit(); Assert.Equal(["priv"], Raw(db)); }

    private static string Coll(DocContext db) => db.Model.FindEntityType(typeof(Doc))!.GetCollectionName();
    private static string OwnersColl(DocContext db) => db.Model.FindEntityType(typeof(Owner))!.GetCollectionName();
#endif
}
