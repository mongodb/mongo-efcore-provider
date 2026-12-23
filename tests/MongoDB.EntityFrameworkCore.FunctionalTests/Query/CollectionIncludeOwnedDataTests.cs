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
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.Infrastructure;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Query;

/// <summary>
/// The entities an <c>Include</c> of a collection loads have their owned types. Without them, saving a tracked one overwrites the stored
/// owned data with nulls and empty arrays.
/// </summary>
[XUnitCollection("QueryTests")]
public class CollectionIncludeOwnedDataTests(TemporaryDatabaseFixture database) : IClassFixture<TemporaryDatabaseFixture>
{
    public class Parent
    {
        public int Id { get; set; }
        public List<Kid> Kids { get; set; } = [];
    }

    public class Kid
    {
        public int Id { get; set; }
        public int? ParentId { get; set; }
        public int? MentorId { get; set; }
        public int? RegionId { get; set; }
        public string Name { get; set; } = "";
        public School? School { get; set; }
        public List<Note> Notes { get; set; } = [];
        public Region? Region { get; set; }
        public List<Toy> Toys { get; set; } = [];
        public List<Kid> Mentored { get; set; } = [];
    }

    public class SpecialKid : Kid
    {
        public Medal? Medal { get; set; }
    }

    public class Medal
    {
        public string Rank { get; set; } = "";
    }

    public class School
    {
        public string Title { get; set; } = "";
        public Teacher? Teacher { get; set; }
    }

    public class Teacher
    {
        public string Name { get; set; } = "";
    }

    public class Note
    {
        public string Text { get; set; } = "";
        public int? AuthorId { get; set; }
        public Region? Author { get; set; }
    }

    public class Toy
    {
        public int Id { get; set; }
        public int? KidId { get; set; }
        public string Name { get; set; } = "";
        public Paint? Paint { get; set; }
    }

    public class Paint
    {
        public string Color { get; set; } = "";
    }

    public class Region
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public int? CountryId { get; set; }
        public Flag? Flag { get; set; }
        public Country? Country { get; set; }
    }

    public class SpecialRegion : Region
    {
        public Crest? Crest { get; set; }
    }

    public class Crest
    {
        public string Motto { get; set; } = "";
    }

    public class Flag
    {
        public int Stripes { get; set; }
    }

    public class Country
    {
        public int Id { get; set; }
    }

    private class OwnedDataDbContext(TemporaryDatabaseFixture database, string suffix, MongoQueryProvider mode, bool autoInclude = false)
        : DbContext(new DbContextOptionsBuilder<OwnedDataDbContext>()
            .UseMongoDB(database.Client, database.MongoDatabase.DatabaseNamespace.DatabaseName, b => b.UseQueryProvider(mode))
            .ReplaceService<Microsoft.EntityFrameworkCore.Infrastructure.IModelCacheKeyFactory, IgnoreCacheKeyFactory>()
            .ConfigureWarnings(x => x.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.CoreEventId.ManyServiceProvidersCreatedWarning))
            .Options)
    {
        public DbSet<Parent> Parents { get; set; } = null!;
        public DbSet<Kid> Kids { get; set; } = null!;
        public DbSet<Toy> Toys { get; set; } = null!;
        public DbSet<Region> Regions { get; set; } = null!;
        public DbSet<Country> Countries { get; set; } = null!;

        protected override void OnModelCreating(ModelBuilder mb)
        {
            mb.Entity<Country>().ToCollection("countries" + suffix);
            mb.Entity<Parent>(p =>
            {
                p.ToCollection("parents" + suffix);
                p.HasMany(x => x.Kids).WithOne().HasForeignKey(x => x.ParentId);
            });
            mb.Entity<Kid>(k =>
            {
                k.ToCollection("kids" + suffix);
                k.OwnsOne(x => x.School, s => s.OwnsOne(x => x.Teacher));
                k.OwnsMany(x => x.Notes, n => n.HasOne(x => x.Author).WithMany().HasForeignKey(x => x.AuthorId));
                k.HasOne(x => x.Region).WithMany().HasForeignKey(x => x.RegionId);
                k.HasMany(x => x.Toys).WithOne().HasForeignKey(x => x.KidId);
                k.HasMany(x => x.Mentored).WithOne().HasForeignKey(x => x.MentorId);
            });
            if (autoInclude)
            {
                mb.Entity<Kid>().Navigation(x => x.Region).AutoInclude();
                mb.Entity<Region>().Navigation(x => x.Country).AutoInclude();
            }

            mb.Entity<SpecialKid>().OwnsOne(x => x.Medal);
            mb.Entity<SpecialRegion>().OwnsOne(x => x.Crest);
            mb.Entity<Toy>(t =>
            {
                t.ToCollection("toys" + suffix);
                t.OwnsOne(x => x.Paint);
            });
            mb.Entity<Region>(r =>
            {
                r.ToCollection("regions" + suffix);
                r.OwnsOne(x => x.Flag);
            });
        }
    }

    private static readonly string[] Collections = ["kids", "toys", "regions"];

    private BsonDocument[] Stored(string suffix)
        => Collections.SelectMany(c => database.MongoDatabase.GetCollection<BsonDocument>(c + suffix)
            .Find(FilterDefinition<BsonDocument>.Empty).Sort("{ _id: 1 }").ToList()).ToArray();

    private string Seed()
    {
        var suffix = "_" + Guid.NewGuid().ToString("N")[..8];

        void Insert(string collection, params string[] documents)
            => database.MongoDatabase.GetCollection<BsonDocument>(collection + suffix).InsertMany(documents.Select(BsonDocument.Parse));

        Insert("parents", "{ _id: 1 }");
        Insert("regions", "{ _id: 1, _t: 'SpecialRegion', Name: 'north', CountryId: null, Flag: { Stripes: 3 }, Crest: { Motto: 'lion' } }");
        Insert("kids",
            """
            { _id: 1, _t: 'Kid', ParentId: 1, MentorId: null, RegionId: 1, Name: 'ann', School: { Title: 'high', Teacher: { Name: 'may' } },
              Notes: [{ AuthorId: null, Text: 'n1' }, { AuthorId: null, Text: 'n2' }] }
            """,
            "{ _id: 2, _t: 'Kid', ParentId: 1, MentorId: 1, RegionId: null, Name: 'bob', School: null, Notes: [] }",
            "{ _id: 3, _t: 'SpecialKid', ParentId: 1, MentorId: 1, RegionId: null, Name: 'cat', School: { Title: 'low', Teacher: null }, Notes: [], Medal: { Rank: 'gold' } }");
        Insert("toys", "{ _id: 1, KidId: 1, Name: 'car', Paint: { Color: 'red' } }", "{ _id: 2, KidId: 1, Name: 'ball', Paint: null }");
        return suffix;
    }

    private static string Describe(Kid k)
        => $"{k.Name}[{k.School?.Title ?? "-"}/{k.School?.Teacher?.Name ?? "-"}|{string.Join(",", k.Notes.Select(n => n.Text))}|"
           + $"{(k.Region is null ? "-" : k.Region.Name + (k.Region.Flag?.Stripes.ToString() ?? "-") + (k.Region as SpecialRegion)?.Crest?.Motto)}|"
           + $"{string.Join(",", k.Toys.OrderBy(t => t.Id).Select(t => t.Name + ":" + (t.Paint?.Color ?? "-")))}]"
           + (k is SpecialKid s ? s.Medal?.Rank ?? "-" : "");

    public static readonly TheoryData<MongoQueryProvider, bool> Modes = new()
    {
        { MongoQueryProvider.Native, true }, { MongoQueryProvider.Native, false },
        { MongoQueryProvider.DriverLinq, true }, { MongoQueryProvider.DriverLinq, false }
    };

    private string Run(MongoQueryProvider mode, bool tracked, Func<OwnedDataDbContext, IQueryable<Parent>> query)
    {
        using var db = new OwnedDataDbContext(database, Seed(), mode);
        var source = query(db);
        return string.Join(" ", (tracked ? source : source.AsNoTracking()).ToList().Single().Kids.OrderBy(k => k.Id).Select(Describe));
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void Included_entities_have_their_owned_types(MongoQueryProvider mode, bool tracked)
        => Assert.Equal("ann[high/may|n1,n2|-|] bob[-/-||-|] cat[low/-||-|]gold", Run(mode, tracked, db => db.Parents.Include(p => p.Kids)));

    [Theory]
    [MemberData(nameof(Modes))]
    public void Entities_referenced_from_included_ones_have_their_owned_types(MongoQueryProvider mode, bool tracked)
        => Assert.Equal("ann[high/may|n1,n2|north3lion|] bob[-/-||-|] cat[low/-||-|]gold",
            Run(mode, tracked, db => db.Parents.Include(p => p.Kids).ThenInclude(k => k.Region)));

    [Theory]
    [MemberData(nameof(Modes))]
    public void Entities_of_a_nested_collection_have_their_owned_types(MongoQueryProvider mode, bool tracked)
        => Assert.Equal("ann[high/may|n1,n2|-|car:red,ball:-] bob[-/-||-|] cat[low/-||-|]gold",
            Run(mode, tracked, db => db.Parents.Include(p => p.Kids).ThenInclude(k => k.Toys)));

    [Theory]
    [MemberData(nameof(Modes))]
    public void Included_entities_of_the_root_type_have_their_own_owned_types(MongoQueryProvider mode, bool tracked)
    {
        using var db = new OwnedDataDbContext(database, Seed(), mode);
        IQueryable<Kid> source = db.Kids.Include(k => k.Mentored).Where(k => k.Id == 1);
        var ann = (tracked ? source : source.AsNoTracking()).ToList().Single();

        Assert.Equal("ann[high/may|n1,n2|-|]", Describe(ann));
        Assert.Equal(["bob[-/-||-|]", "cat[low/-||-|]gold"], ann.Mentored.OrderBy(k => k.Id).Select(Describe));
    }

    [Theory]
    [InlineData(MongoQueryProvider.Native)]
    [InlineData(MongoQueryProvider.DriverLinq)]
    public void Saving_included_entities_keeps_their_stored_owned_data(MongoQueryProvider mode)
    {
        Func<OwnedDataDbContext, IQueryable<object>>[] queries =
        [
            db => db.Parents.Include(p => p.Kids),
            db => db.Parents.Include(p => p.Kids).ThenInclude(k => k.Region),
            db => db.Parents.Include(p => p.Kids).ThenInclude(k => k.Toys),
            db => db.Kids.Include(k => k.Mentored)
        ];

        foreach (var query in queries)
        {
            var suffix = Seed();
            var expected = Stored(suffix);
            using (var db = new OwnedDataDbContext(database, suffix, mode))
            {
                Assert.NotEmpty(query(db).ToList());
                foreach (var entry in db.ChangeTracker.Entries().Where(e => e.Metadata.FindProperty("Name") != null && !e.Metadata.IsOwned()))
                {
                    var name = entry.Property("Name");
                    name.CurrentValue += "!";
                    var document = expected.Single(d => d["_id"] == (int)entry.Property("Id").CurrentValue! && d["Name"] == (string)name.OriginalValue!);
                    document["Name"] = (string)name.CurrentValue!;
                }

                db.SaveChanges();
            }

            Assert.All(expected.Zip(Stored(suffix)), d => Assert.Equal(d.First.ToJson(), d.Second.ToJson()));
        }
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void Includes_that_are_not_translated_are_refused(MongoQueryProvider mode, bool tracked)
    {
        // From an element of the included entity's owned collection, and a second hop from a referenced entity. Both were left null.
        var throughOwned = Assert.Throws<InvalidOperationException>(() => Run(mode, tracked,
            db => db.Parents.Include(p => p.Kids).ThenInclude(k => k.Notes).ThenInclude(n => n.Author)));
        Assert.Contains("could not be translated", throughOwned.Message);

        var secondHop = Assert.Throws<InvalidOperationException>(() => Run(mode, tracked,
            db => db.Parents.Include(p => p.Kids).ThenInclude(k => k.Region).ThenInclude(r => r!.Country)));
        Assert.Contains("could not be translated", secondHop.Message);
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void Automatic_includes_that_are_not_translated_are_refused(MongoQueryProvider mode, bool tracked)
    {
        // Region is included automatically, and so is the second hop from it, which was left null.
        using var db = new OwnedDataDbContext(database, Seed(), mode, autoInclude: true);
        var source = tracked ? db.Parents.Include(p => p.Kids) : db.Parents.Include(p => p.Kids).AsNoTracking();

        Assert.Contains("could not be translated", Assert.Throws<InvalidOperationException>(() => source.ToList()).Message);
        Assert.Equal("ann[high/may|n1,n2|-|] bob[-/-||-|] cat[low/-||-|]gold",
            string.Join(" ", source.IgnoreAutoIncludes().ToList().Single().Kids.OrderBy(k => k.Id).Select(Describe)));
    }
}
