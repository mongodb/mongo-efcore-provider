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
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Metadata.Conventions.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.Metadata;
using MongoDB.EntityFrameworkCore.Metadata.Conventions;

namespace MongoDB.EntityFrameworkCore.UnitTests.Metadata;

public class IndexNamingAndOptionsTests
{
    class Vehicle
    {
        public ObjectId Id { get; set; }
        public string Name { get; set; }
        public int Age { get; set; }
        public float[] Vec { get; set; }
        public Panel Front { get; set; }
        public Panel Back { get; set; }
    }

    class Panel
    {
        public float[] Vec { get; set; }
    }

    private static string[] VectorIndexNames(DbContext db)
        => db.GetService<IDesignTimeModel>().Model.GetEntityTypes()
            .SelectMany(e => e.GetDeclaredIndexes())
            .Select(i => i.Name!)
            .Order(StringComparer.Ordinal)
            .ToArray();

    // EF8 has no HasIndex overload taking a name on an owned type's builder.
    private static void AddNamedVectorIndex(OwnedNavigationBuilder<Vehicle, Panel> builder, string name)
        => builder.OwnedEntityType.AddIndex(builder.Property(x => x.Vec).Metadata, name)
            .SetVectorIndexOptions(new VectorIndexOptions(VectorSimilarity.Cosine, 2));

    [Fact]
    public void Vector_indexes_on_two_owned_types_get_distinct_default_names()
    {
        using var db = SingleEntityDbContext.Create<Vehicle>(mb => mb.Entity<Vehicle>(b =>
        {
            b.Ignore(v => v.Vec);
            b.OwnsOne(v => v.Front, o => o.HasIndex(x => x.Vec).IsVectorIndex(VectorSimilarity.Cosine, 2));
            b.OwnsOne(v => v.Back, o => o.HasIndex(x => x.Vec).IsVectorIndex(VectorSimilarity.Cosine, 2));
        }));

        Assert.Equal(["Back_VecVectorIndex", "Front_VecVectorIndex"], VectorIndexNames(db));
    }

    [Fact]
    public void Root_vector_index_keeps_its_name_when_an_owned_one_would_collide()
    {
        using var db = SingleEntityDbContext.Create<Vehicle>(mb => mb.Entity<Vehicle>(b =>
        {
            b.HasIndex(v => v.Vec).IsVectorIndex(VectorSimilarity.Cosine, 2);
            b.OwnsOne(v => v.Front, o => o.HasIndex(x => x.Vec).IsVectorIndex(VectorSimilarity.Cosine, 2));
            b.Ignore(v => v.Back);
        }));

        Assert.Equal(["Front_VecVectorIndex", "VecVectorIndex"], VectorIndexNames(db));
    }

    [Fact]
    public void Default_name_is_qualified_when_it_matches_an_explicit_name_elsewhere()
    {
        using var db = SingleEntityDbContext.Create<Vehicle>(mb => mb.Entity<Vehicle>(b =>
        {
            b.Ignore(v => v.Vec);
            b.OwnsOne(v => v.Front, o => AddNamedVectorIndex(o, "VecVectorIndex"));
            b.OwnsOne(v => v.Back, o => o.HasIndex(x => x.Vec).IsVectorIndex(VectorSimilarity.Cosine, 2));
        }));

        Assert.Equal(["Back_VecVectorIndex", "VecVectorIndex"], VectorIndexNames(db));
    }

    [Fact]
    public void Single_owned_vector_index_keeps_the_unqualified_name()
    {
        using var db = SingleEntityDbContext.Create<Vehicle>(mb => mb.Entity<Vehicle>(b =>
        {
            b.Ignore(v => v.Vec);
            b.OwnsOne(v => v.Front, o => o.HasIndex(x => x.Vec).IsVectorIndex(VectorSimilarity.Cosine, 2));
            b.Ignore(v => v.Back);
        }));

        Assert.Equal(["VecVectorIndex"], VectorIndexNames(db));
    }

    class PathNamingConvention(ProviderConventionSetBuilderDependencies dependencies) : IndexNamingConvention(dependencies)
    {
        protected override void ReplaceIndex(IConventionIndex index)
        {
            var entityType = index.DeclaringEntityType;
            var options = index.GetVectorIndexOptions();
            entityType.RemoveIndex(index);
            entityType.AddIndex(index.Properties, "vec_" + entityType.GetContainingElementName())!
                .SetVectorIndexOptions(options);
        }
    }

    class CustomNamingContext(DbContextOptions options) : DbContext(options)
    {
        protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
            => configurationBuilder.Conventions.Replace<IndexNamingConvention>(
                services => new PathNamingConvention(services.GetRequiredService<ProviderConventionSetBuilderDependencies>()));

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<Vehicle>(b =>
            {
                b.Ignore(v => v.Vec);
                b.OwnsOne(v => v.Front, o => o.HasIndex(x => x.Vec).IsVectorIndex(VectorSimilarity.Cosine, 2));
                b.OwnsOne(v => v.Back, o => o.HasIndex(x => x.Vec).IsVectorIndex(VectorSimilarity.Cosine, 2));
            });
    }

    [Fact]
    public void An_overridden_naming_convention_names_indexes_whose_default_names_would_collide()
    {
        using var db = new CustomNamingContext(
            new DbContextOptionsBuilder().UseMongoDB("mongodb://localhost:27017", "UnitTests")
                .ConfigureWarnings(w => w.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning))
                .Options);

        Assert.Equal(["vec_Back", "vec_Front"], VectorIndexNames(db));
    }

    [Fact]
    public void Validate_throws_when_different_vector_indexes_are_given_the_same_name()
    {
        using var db = SingleEntityDbContext.Create<Vehicle>(mb => mb.Entity<Vehicle>(b =>
        {
            b.Ignore(v => v.Vec);
            b.OwnsOne(v => v.Front, o => AddNamedVectorIndex(o, "Same"));
            b.OwnsOne(v => v.Back, o => AddNamedVectorIndex(o, "Same"));
        }));

        Assert.Contains(
            "has more than one vector index named 'Same'",
            Assert.Throws<InvalidOperationException>(() => db.Model).Message);
    }

    [Fact]
    public void An_explicit_name_is_kept_when_the_same_property_also_has_an_unnamed_index()
    {
        using var db = SingleEntityDbContext.Create<Vehicle>(mb => mb.Entity<Vehicle>(b =>
        {
            b.Ignore(v => v.Vec);
            b.OwnsOne(v => v.Front, o =>
            {
                o.HasIndex(x => x.Vec).IsVectorIndex(VectorSimilarity.Cosine, 2);
                AddNamedVectorIndex(o, "Shared");
            });
            b.OwnsOne(v => v.Back, o => AddNamedVectorIndex(o, "Shared"));
        }));

        Assert.Contains(
            "has more than one vector index named 'Shared'",
            Assert.Throws<InvalidOperationException>(() => db.Model).Message);
    }

    [Fact]
    public void Index_documents_built_from_shared_options_do_not_change_them()
    {
        var options = new CreateIndexOptions<BsonDocument> { Sparse = true };
        using var db = SingleEntityDbContext.Create<Vehicle>(mb => mb.Entity<Vehicle>(b =>
        {
            b.Ignore(v => v.Vec);
            b.Ignore(v => v.Front);
            b.Ignore(v => v.Back);
            b.HasIndex(v => v.Name).IsUnique().HasCreateIndexOptions(options);
            b.HasIndex(v => v.Age).HasCreateIndexOptions(options);
        }));

        var models = db.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(Vehicle))!.GetIndexes()
            .Select(i => i.CreateIndexDocument())
            .ToDictionary(m => m.Options.Name);

        Assert.True(models["Name_1"].Options.Unique);
        Assert.False(models["Age_1"].Options.Unique);
        Assert.All(models.Values, m => Assert.True(m.Options.Sparse));
        Assert.Null(options.Name);
        Assert.Null(options.Unique);
    }
}
