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
using Microsoft.EntityFrameworkCore.Diagnostics;
using MongoDB.Bson;
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.FunctionalTests.Utilities;
using MongoDB.EntityFrameworkCore.Infrastructure;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Query;

/// <summary>
/// A filter on an included collection (the user's, or a query filter), its
/// ordering and its paging are either applied or refused, never ignored. EF puts them below the <c>Select</c> it adds for an owned type
/// or a <c>ThenInclude</c>, and below the join it adds for a reference.
/// </summary>
[XUnitCollection("QueryTests")]
public class CollectionIncludeFilterTests(TemporaryDatabaseFixture database) : IClassFixture<TemporaryDatabaseFixture>
{
    public class Owner
    {
        public int Id { get; set; }
        public int? HomeId { get; set; }
        public List<Kid> Kids { get; set; } = [];
        public List<Plain> Plains { get; set; } = [];
        public List<Line> Lines { get; set; } = [];
    }

    // Has an owned type.
    public class Kid
    {
        public int Id { get; set; }
        public int Age { get; set; }
        public int Group { get; set; }
        public int? OwnerId { get; set; }
        public int? RegionId { get; set; }
        public Region? Region { get; set; }
        public Badge? Badge { get; set; }
        public List<Tag> Tags { get; set; } = [];
    }

    public class Tag
    {
        public int Id { get; set; }
    }

    // Has a composite key.
    public class Line
    {
        public int OwnerId { get; set; }
        public int No { get; set; }
    }

    // Has none.
    public class Plain
    {
        public int Id { get; set; }
        public int Age { get; set; }
        public int Group { get; set; }
        public int? OwnerId { get; set; }
        public int? RegionId { get; set; }
        public Region? Region { get; set; }
    }

    public class Badge
    {
        public int Level { get; set; }
    }

    public class Region
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public int Group { get; set; }
        public List<Owner> Owners { get; set; } = [];
    }

    public enum FilterModel
    {
        Unfiltered,
        ConstantFilter,
        ContextFilter,
        FilterOnNavigation,
        AutoIncludeWithContextFilter,
        FilterOnReferenced,
        ManyToMany
    }

    private class FilterDbContext(TemporaryDatabaseFixture database, string suffix, MongoQueryProvider mode, FilterModel model)
        : DbContext(new DbContextOptionsBuilder<FilterDbContext>()
            .UseMongoDB(database.Client, database.MongoDatabase.DatabaseNamespace.DatabaseName, b => b.UseQueryProvider(mode))
            .ReplaceService<Microsoft.EntityFrameworkCore.Infrastructure.IModelCacheKeyFactory, IgnoreCacheKeyFactory>()
            .ConfigureWarnings(x => x.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning))
            .Options)
    {
        public int CurrentGroup { get; } = 1;

        public DbSet<Owner> Owners { get; set; } = null!;
        public DbSet<Kid> Kids { get; set; } = null!;
        public DbSet<Plain> Plains { get; set; } = null!;
        public DbSet<Region> Regions { get; set; } = null!;

        protected override void OnModelCreating(ModelBuilder mb)
        {
            mb.Entity<Owner>().ToCollection("owners" + suffix);
            mb.Entity<Line>(l =>
            {
                l.ToCollection("lines" + suffix);
                l.HasKey(x => new { x.OwnerId, x.No });
            });
            if (model == FilterModel.ManyToMany)
            {
                mb.Entity<Kid>().HasMany(k => k.Tags).WithMany();
            }
            else
            {
                mb.Entity<Kid>().Ignore(k => k.Tags);
            }

            mb.Entity<Region>(r =>
            {
                r.ToCollection("regions" + suffix);
                r.HasMany(x => x.Owners).WithOne().HasForeignKey(x => x.HomeId);
                if (model == FilterModel.FilterOnReferenced)
                {
                    r.HasQueryFilter(x => x.Group == CurrentGroup);
                }
            });
            mb.Entity<Kid>(k =>
            {
                k.ToCollection("kids" + suffix);
                k.OwnsOne(x => x.Badge);
                switch (model)
                {
                    case FilterModel.ConstantFilter:
                        k.HasQueryFilter(x => x.Group == 1);
                        break;
                    case FilterModel.ContextFilter:
                        k.HasQueryFilter(x => x.Group == CurrentGroup);
                        break;
                    case FilterModel.FilterOnNavigation:
                        k.HasQueryFilter(x => x.Region!.Group == CurrentGroup);
                        break;
                    case FilterModel.AutoIncludeWithContextFilter:
                        k.HasQueryFilter(x => x.Group == CurrentGroup);
                        k.Navigation(x => x.Region).AutoInclude();
                        break;
                }
            });
            mb.Entity<Plain>(p =>
            {
                p.ToCollection("plains" + suffix);
                switch (model)
                {
                    case FilterModel.ConstantFilter:
                        p.HasQueryFilter(x => x.Group == 1);
                        break;
                    case FilterModel.ContextFilter:
                        p.HasQueryFilter(x => x.Group == CurrentGroup);
                        break;
                    case FilterModel.FilterOnNavigation:
                        p.HasQueryFilter(x => x.Region!.Group == CurrentGroup);
                        break;
                    case FilterModel.AutoIncludeWithContextFilter:
                        p.HasQueryFilter(x => x.Group == CurrentGroup);
                        p.Navigation(x => x.Region).AutoInclude();
                        break;
                }
            });
        }
    }

    // Ids 1-3 with ages 5, 9 and 7. The second is in another group, and so is its region.
    private string Seed()
    {
        var suffix = "_" + Guid.NewGuid().ToString("N")[..8];
        var db = database.MongoDatabase;

        void Insert(string collection, params BsonDocument[] documents)
            => db.GetCollection<BsonDocument>(collection + suffix).InsertMany(documents);

        BsonDocument Child(int id, int age, int group) => new()
        {
            { "_id", id }, { "Age", age }, { "Group", group }, { "OwnerId", 1 }, { "RegionId", group },
            { "Badge", new BsonDocument("Level", id) }
        };

        Insert("owners", new BsonDocument { { "_id", 1 }, { "HomeId", 1 } });
        Insert("regions",
            new BsonDocument { { "_id", 1 }, { "Name", "north" }, { "Group", 1 } },
            new BsonDocument { { "_id", 2 }, { "Name", "south" }, { "Group", 2 } });
        Insert("kids", Child(1, 5, 1), Child(2, 9, 2), Child(3, 7, 1));
        Insert("lines", new[] { 2, 3, 1 }.Select(n => new BsonDocument("_id", new BsonDocument { { "OwnerId", 1 }, { "No", n } })).ToArray());
        Insert("plains", Child(1, 5, 1), Child(2, 9, 2), Child(3, 7, 1));
        return suffix;
    }

    private static string Describe(Owner o)
        => string.Join(" ", o.Kids.Select(k => $"{k.Id}:{k.Region?.Name ?? "-"}").Concat(o.Plains.Select(k => $"p{k.Id}:{k.Region?.Name ?? "-"}")));

    public static readonly TheoryData<MongoQueryProvider, bool> Modes = new()
    {
        { MongoQueryProvider.NativeOnly, true }, { MongoQueryProvider.NativeOnly, false },
        { MongoQueryProvider.Native, true }, { MongoQueryProvider.Native, false },
        { MongoQueryProvider.DriverLinq, true }, { MongoQueryProvider.DriverLinq, false }
    };

    private string Run<T>(MongoQueryProvider mode, bool tracked, FilterModel model, Func<FilterDbContext, IQueryable<T>> query)
        where T : class
    {
        using var db = new FilterDbContext(database, Seed(), mode, model);
        var source = query(db);
        return string.Join(" ", (tracked ? source : source.AsNoTracking()).ToList()
            .SelectMany(e => e is Region r ? r.Owners : [(Owner)(object)e]).Select(Describe));
    }

    private void AssertRefused<T>(MongoQueryProvider mode, bool tracked, FilterModel model, Func<FilterDbContext, IQueryable<T>> query)
        where T : class
    {
        // Reported by what was returned, so that a filter that is dropped shows the rows it let through.
        string? returned = null;
        var exception = Record.Exception(() => returned = Run(mode, tracked, model, query));
        Assert.True(exception is InvalidOperationException, $"Expected a refusal, but got {exception?.ToString() ?? returned}");
        Assert.Contains("could not be translated", exception!.Message);
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void User_filter_is_refused(MongoQueryProvider mode, bool tracked)
    {
        var minAge = 6;
        AssertRefused(mode, tracked, FilterModel.Unfiltered, db => db.Owners.Include(o => o.Kids.Where(k => k.Age > 6)));
        AssertRefused(mode, tracked, FilterModel.Unfiltered, db => db.Owners.Include(o => o.Plains.Where(k => k.Age > 6)));
        AssertRefused(mode, tracked, FilterModel.Unfiltered, db => db.Owners.Include(o => o.Kids.Where(k => k.Age > minAge)));
        AssertRefused(mode, tracked, FilterModel.Unfiltered, db => db.Owners.Include(o => o.Plains.Where(k => k.Age > minAge)));
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void User_filter_before_a_reference_ThenInclude_is_refused(MongoQueryProvider mode, bool tracked)
    {
        var minAge = 6;
        AssertRefused(mode, tracked, FilterModel.Unfiltered, db => db.Owners.Include(o => o.Kids.Where(k => k.Age > 6)).ThenInclude(k => k.Region));
        AssertRefused(mode, tracked, FilterModel.Unfiltered, db => db.Owners.Include(o => o.Plains.Where(k => k.Age > 6)).ThenInclude(k => k.Region));
        AssertRefused(mode, tracked, FilterModel.Unfiltered, db => db.Owners.Include(o => o.Kids.Where(k => k.Age > minAge)).ThenInclude(k => k.Region));
        AssertRefused(mode, tracked, FilterModel.Unfiltered, db => db.Owners.Include(o => o.Plains.Where(k => k.Region!.Name == "north")));
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void Query_filter_of_the_included_type_is_refused(MongoQueryProvider mode, bool tracked)
    {
        foreach (var model in new[] { FilterModel.ConstantFilter, FilterModel.ContextFilter, FilterModel.FilterOnNavigation, FilterModel.AutoIncludeWithContextFilter })
        {
            AssertRefused(mode, tracked, model, db => db.Owners.Include(o => o.Kids));
            AssertRefused(mode, tracked, model, db => db.Owners.Include(o => o.Plains));
            AssertRefused(mode, tracked, model, db => db.Owners.Include(o => o.Kids).ThenInclude(k => k.Region));
            AssertRefused(mode, tracked, model, db => db.Owners.Include(o => o.Plains).ThenInclude(k => k.Region));
        }

        Assert.Equal("1:north 2:south 3:north", Run(mode, tracked, FilterModel.ContextFilter,
            db => db.Owners.IgnoreQueryFilters().Include(o => o.Kids.OrderBy(k => k.Id)).ThenInclude(k => k.Region)));
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void Query_filter_of_a_referenced_type_is_refused(MongoQueryProvider mode, bool tracked)
    {
        AssertRefused(mode, tracked, FilterModel.FilterOnReferenced, db => db.Owners.Include(o => o.Kids).ThenInclude(k => k.Region));
        AssertRefused(mode, tracked, FilterModel.FilterOnReferenced, db => db.Owners.Include(o => o.Plains).ThenInclude(k => k.Region));
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void Ordering_and_paging_before_a_reference_ThenInclude_are_applied(MongoQueryProvider mode, bool tracked)
    {
        Assert.Equal("2:south 3:north", Run(mode, tracked, FilterModel.Unfiltered,
            db => db.Owners.Include(o => o.Kids.OrderByDescending(k => k.Age).Take(2)).ThenInclude(k => k.Region)));
        Assert.Equal("p3:north p1:north", Run(mode, tracked, FilterModel.Unfiltered,
            db => db.Owners.Include(o => o.Plains.OrderByDescending(k => k.Age).Skip(1)).ThenInclude(k => k.Region)));
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void Ordering_by_a_member_of_the_referenced_entity_is_refused(MongoQueryProvider mode, bool tracked)
        => AssertRefused(mode, tracked, FilterModel.Unfiltered,
            db => db.Owners.Include(o => o.Plains.OrderBy(k => k.Region!.Group)).ThenInclude(k => k.Region));

    [Theory]
    [MemberData(nameof(Modes))]
    public void Paging_by_a_captured_variable_is_refused(MongoQueryProvider mode, bool tracked)
    {
        var count = 1;
        AssertRefused(mode, tracked, FilterModel.Unfiltered, db => db.Owners.Include(o => o.Kids.OrderBy(k => k.Id).Take(count)));
        AssertRefused(mode, tracked, FilterModel.Unfiltered, db => db.Owners.Include(o => o.Plains.OrderBy(k => k.Id).Take(count)));
        AssertRefused(mode, tracked, FilterModel.Unfiltered, db => db.Owners.Include(o => o.Plains.OrderBy(k => k.Id).Skip(count)));
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void Ordering_and_paging_beside_an_owned_type_are_applied(MongoQueryProvider mode, bool tracked)
        => Assert.Equal("2:- 3:-", Run(mode, tracked, FilterModel.Unfiltered,
            db => db.Owners.Include(o => o.Kids.OrderByDescending(k => k.Age).Take(2))));

    [Theory]
    [MemberData(nameof(Modes))]
    public void Filters_below_a_nested_collection_are_refused(MongoQueryProvider mode, bool tracked)
    {
        var minAge = 6;
        AssertRefused(mode, tracked, FilterModel.Unfiltered,
            db => db.Regions.Include(r => r.Owners).ThenInclude(o => o.Kids.Where(k => k.Age > 6)));
        AssertRefused(mode, tracked, FilterModel.Unfiltered,
            db => db.Regions.Include(r => r.Owners).ThenInclude(o => o.Plains.Where(k => k.Age > minAge)));
        AssertRefused(mode, tracked, FilterModel.ContextFilter, db => db.Regions.Include(r => r.Owners).ThenInclude(o => o.Kids));
        AssertRefused(mode, tracked, FilterModel.ContextFilter, db => db.Regions.Include(r => r.Owners).ThenInclude(o => o.Plains));
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void Ordering_by_a_member_of_a_composite_key_is_applied(MongoQueryProvider mode, bool tracked)
    {
        using var db = new FilterDbContext(database, Seed(), mode, FilterModel.Unfiltered);
        var source = db.Owners.Include(o => o.Lines.OrderByDescending(l => l.No).Take(2));
        Assert.Equal([3, 2], (tracked ? source : source.AsNoTracking()).ToList().Single().Lines.Select(l => l.No));
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void ThenInclude_of_a_many_to_many_navigation_is_refused(MongoQueryProvider mode, bool tracked)
    {
        AssertRefused(mode, tracked, FilterModel.ManyToMany, db => db.Owners.Include(o => o.Kids).ThenInclude(k => k.Tags));
        AssertRefused(mode, tracked, FilterModel.ManyToMany,
            db => db.Owners.Include(o => o.Kids).ThenInclude(k => k.Region).Include(o => o.Kids).ThenInclude(k => k.Tags));
    }
}
