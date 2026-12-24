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
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using MongoDB.Driver;
using MongoDB.EntityFrameworkCore.FunctionalTests.Utilities;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Update;

/// <summary>
/// Removing or inserting an owned collection item renumbers the ordinal keys of the items after it. Those new keys must
/// be accepted by EF Core, or the next save with the same context cannot find the owner of anything added to them.
/// </summary>
public class OwnedCollectionRenumberingTests(TemporaryDatabaseFixture database)
    : IClassFixture<TemporaryDatabaseFixture>
{
    public class Root
    {
        public Guid Id { get; set; }
        public int Version { get; set; }
        public List<Line> Lines { get; set; } = [];
        public Box? Box { get; set; }
    }

    public class Box
    {
        public List<Line> Lines { get; set; } = [];
    }

    public class Line
    {
        public string Name { get; set; } = null!;
        public Extra? Extra { get; set; }
        public List<Sub> Subs { get; set; } = [];
    }

    public class Extra
    {
        public string V { get; set; } = null!;
    }

    public class Sub
    {
        public string V { get; set; } = null!;
    }

    [Theory]
    [InlineData("RemoveFirstLine", "AddSubToFirstLine", false)]
    [InlineData("RemoveFirstLine", "AddSubToFirstLine", true)]
    [InlineData("RemoveFirstLine", "AddSubToLastLine", false)]
    [InlineData("RemoveFirstLine", "AddSubToLastLine", true)]
    [InlineData("InsertLineAtStart", "AddSubToLastLine", false)]
    [InlineData("InsertLineAtStart", "AddSubToLastLine", true)]
    [InlineData("RemoveFirstLine", "ReplaceReferenceOnFirstLine", false)]
    [InlineData("RemoveFirstLine", "ReplaceReferenceOnFirstLine", true)]
    [InlineData("RemoveFirstTwoLines", "ReplaceReferenceOnFirstLine", false)]
    [InlineData("RemoveFirstTwoLines", "ReplaceReferenceOnFirstLine", true)]
    [InlineData("RemoveFirstSub", "AddSubToFirstLine", false)]
    [InlineData("RemoveFirstSub", "AddSubToFirstLine", true)]
    public async Task Save_after_renumbering_save_succeeds(string firstEdit, string secondEdit, bool async)
    {
        var collection = database.CreateCollection<Root>(values: [firstEdit, secondEdit, async]);
        var id = Seed(collection);

        string expected;
        using (var db = SingleEntityDbContext.Create(collection, Configure))
        {
            var root = db.Entities.Single(r => r.Id == id);

            Edit(root, firstEdit);
            await Save(db, async);
            Assert.False(db.ChangeTracker.HasChanges());

            Edit(root, secondEdit);
            await Save(db, async);
            Assert.False(db.ChangeTracker.HasChanges());

            expected = Describe(root);
        }

        AssertStored(collection, id, expected);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Save_after_renumbering_under_owned_reference_succeeds(bool async)
    {
        var collection = database.CreateCollection<Root>(values: [async]);
        var id = Seed(collection);

        using (var db = SingleEntityDbContext.Create(collection, Configure))
        {
            var lines = db.Entities.Single(r => r.Id == id).Box!.Lines;

            lines.RemoveAt(0);
            await Save(db, async);

            lines[0].Subs.Add(new Sub { V = "new" });
            await Save(db, async);
            Assert.False(db.ChangeTracker.HasChanges());
        }

        using var verify = SingleEntityDbContext.Create(collection, Configure);
        var stored = verify.Entities.Single(r => r.Id == id).Box!.Lines;
        Assert.Equal(["b", "c"], stored.Select(l => l.Name));
        Assert.Equal(["b1", "b2", "new"], stored[0].Subs.Select(s => s.V));
    }

    [Theory]
    [InlineData("RemoveFirstSub", false)]
    [InlineData("RemoveFirstSub", true)]
    [InlineData("RemoveFirstLine", false)]
    [InlineData("RemoveFirstLine", true)]
    [InlineData("RemoveFirstTwoLines", false)]
    [InlineData("RemoveFirstTwoLines", true)]
    [InlineData("InsertLineAtStart", false)]
    [InlineData("InsertLineAtStart", true)]
    [InlineData("RemoveFirstBoxLine", false)]
    [InlineData("RemoveFirstBoxLine", true)]
    public async Task Renumbering_save_can_be_retried_after_it_fails(string edit, bool async)
    {
        var collection = database.CreateCollection<Root>(values: [edit, async]);
        var id = Seed(collection);
        var versionFilter = Builders<Root>.Filter.Eq(r => r.Id, id);

        string expected;
        using (var db = SingleEntityDbContext.Create(collection, Configure))
        {
            var root = db.Entities.Single(r => r.Id == id);
            Edit(root, edit);

            collection.UpdateOne(versionFilter, Builders<Root>.Update.Set("Version", 1));
            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => Save(db, async));

            collection.UpdateOne(versionFilter, Builders<Root>.Update.Set("Version", 0));
            await Save(db, async);
            Assert.False(db.ChangeTracker.HasChanges());

            Edit(root, edit == "RemoveFirstBoxLine" ? "AddSubToFirstBoxLine" : "AddSubToFirstLine");
            await Save(db, async);

            expected = Describe(root);
        }

        AssertStored(collection, id, expected);
    }

    private static Guid Seed(IMongoCollection<Root> collection)
    {
        using var db = SingleEntityDbContext.Create(collection, Configure);
        var root = new Root
        {
            Id = Guid.NewGuid(),
            Lines = [NewLine("a"), NewLine("b"), NewLine("c")],
            Box = new Box { Lines = [NewLine("a"), NewLine("b"), NewLine("c")] }
        };
        db.Add(root);
        db.SaveChanges();
        return root.Id;
    }

    private static async Task Save(DbContext db, bool async)
    {
        if (async)
        {
            await db.SaveChangesAsync();
        }
        else
        {
            db.SaveChanges();
        }
    }

    private static void AssertStored(IMongoCollection<Root> collection, Guid id, string expected)
    {
        using var db = SingleEntityDbContext.Create(collection, Configure);
        Assert.Equal(expected, Describe(db.Entities.Single(r => r.Id == id)));
    }

    private static void Configure(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Root>().Property(r => r.Version).IsConcurrencyToken();
        modelBuilder.Entity<Root>().OwnsMany(r => r.Lines, ConfigureLine);
        modelBuilder.Entity<Root>().OwnsOne(r => r.Box, box => box.OwnsMany(b => b.Lines, ConfigureLine));
    }

    private static void ConfigureLine<TOwner>(OwnedNavigationBuilder<TOwner, Line> line) where TOwner : class
    {
        line.OwnsOne(x => x.Extra);
        line.OwnsMany(x => x.Subs);
    }

    private static Line NewLine(string name)
        => new() { Name = name, Extra = new Extra { V = name }, Subs = [new Sub { V = name + "1" }, new Sub { V = name + "2" }] };

    private static void Edit(Root root, string edit)
    {
        switch (edit)
        {
            case "RemoveFirstLine":
                root.Lines.RemoveAt(0);
                break;
            case "RemoveFirstTwoLines":
                root.Lines.RemoveRange(0, 2);
                break;
            case "RemoveFirstBoxLine":
                root.Box!.Lines.RemoveAt(0);
                break;
            case "AddSubToFirstBoxLine":
                root.Box!.Lines[0].Subs.Add(new Sub { V = "new" });
                break;
            case "RemoveFirstSub":
                root.Lines[0].Subs.RemoveAt(0);
                break;
            case "InsertLineAtStart":
                root.Lines.Insert(0, NewLine("z"));
                break;
            case "AddSubToFirstLine":
                root.Lines[0].Subs.Add(new Sub { V = "new" });
                break;
            case "AddSubToLastLine":
                root.Lines[^1].Subs.Add(new Sub { V = "new" });
                break;
            case "ReplaceReferenceOnFirstLine":
                root.Lines[0].Extra = new Extra { V = "new" };
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(edit), edit, null);
        }
    }

    private static string Describe(Root root)
        => string.Join(";", root.Lines.Concat(root.Box?.Lines ?? [])
            .Select(l => $"{l.Name}/{l.Extra?.V}/{string.Join(",", l.Subs.Select(s => s.V))}"));
}
