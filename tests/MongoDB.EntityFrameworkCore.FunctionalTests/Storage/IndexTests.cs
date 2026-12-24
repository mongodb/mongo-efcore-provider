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

using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.Metadata;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Storage;

public class IndexTests(AtlasTemporaryDatabaseFixture database)
    : IClassFixture<AtlasTemporaryDatabaseFixture>
{
    class SimpleEntity
    {
        public Guid Id { get; set; }
        public float[] Floats { get; set; }

        [NotMapped] public float[] MoreFloats { get; set; }

        public string Filter1 { get; set; }
        public int Filter2 { get; set; }
        public bool Filter3 { get; set; }

        public NestedEntity1 Nested { get; set; }
    }

    class NestedEntity1
    {
        public NestedEntity2 Nested { get; set; }
        public decimal FilterN1 { get; set; }
        public float[] Floats { get; set; }
    }

    class NestedEntity2
    {
        public long FilterN2 { get; set; }
        public double[] Doubles { get; set; }
    }

    class EntityWithTwoOwnedTypes
    {
        public Guid Id { get; set; }
        public FirstOwnedType First { get; set; }
        public SecondOwnedType Second { get; set; }
    }

    class FirstOwnedType
    {
        public string Name { get; set; }
        public float[] Floats { get; set; }
    }

    class SecondOwnedType
    {
        public double[] Doubles { get; set; }
    }

    class EntityWithThreeOwnedTypes
    {
        public Guid Id { get; set; }
        public FirstOwnedType First { get; set; }
        public SecondOwnedType Second { get; set; }
        public ThirdOwnedType Third { get; set; }
    }

    class ThirdOwnedType
    {
        public float[] Embeddings { get; set; }
    }

    [AtlasTheory]
    [InlineData(false, false, false)]
    [InlineData(true, true, true)]
    [InlineData(false, false, true)]
    [InlineData(true, true, false)]
    public async Task Create_vector_index_in_EnsureCreated(bool async, bool useStrings, bool useOptions)
    {
        var collection = database.CreateCollection<SimpleEntity>(values: async);
        using var db = SingleEntityDbContext.Create(collection,
            b =>
            {
                _ = useStrings
                    ? b.Entity(typeof(SimpleEntity).FullName!)
                        .HasIndex("Floats")
                        .IsVectorIndex(VectorSimilarity.Cosine, 2)
                    : b.Entity<SimpleEntity>()
                        .HasIndex(e => e.Floats)
                        .IsVectorIndex(VectorSimilarity.Cosine, 2);
            });

        if (useOptions)
        {
            var options = new MongoDatabaseCreationOptions();
            _ = async ? await db.Database.EnsureCreatedAsync(options) : db.Database.EnsureCreated(options);
        }
        else
        {
            _ = async ? await db.Database.EnsureCreatedAsync() : db.Database.EnsureCreated();
        }

        ValidateIndex("FloatsVectorIndex", collection, "Floats", 2, "cosine", expectedFilterPaths: null);
    }

    [AtlasTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Create_vector_index_after_EnsureCreated(bool async)
    {
        var collection = database.CreateCollection<SimpleEntity>(values: async);
        using var db = SingleEntityDbContext.Create(collection,
            b => b.Entity<SimpleEntity>().HasIndex(e => e.Floats).IsVectorIndex(VectorSimilarity.Cosine, 2));

        var options = new MongoDatabaseCreationOptions(CreateMissingVectorIndexes: false, WaitForVectorIndexes: false);

        if (async)
        {
            await db.Database.EnsureCreatedAsync(options);

            Assert.Equal(0, GetVectorIndexCount(collection));

            await db.Database.CreateMissingVectorIndexesAsync();
            await db.Database.WaitForVectorIndexesAsync();
        }
        else
        {
            db.Database.EnsureCreated(options);

            Assert.Equal(0, GetVectorIndexCount(collection));

            db.Database.CreateMissingVectorIndexes();
            db.Database.WaitForVectorIndexes();
        }

        ValidateIndex("FloatsVectorIndex", collection, "Floats", 2, "cosine", expectedFilterPaths: null);
    }

    [AtlasTheory]
    [InlineData(false, false, false)]
    [InlineData(true, true, true)]
    [InlineData(false, false, true)]
    [InlineData(true, true, false)]
    public async Task Create_vector_index_on_nested_entity_in_EnsureCreated(bool async, bool useStrings, bool useOptions)
    {
        var collection = database.CreateCollection<SimpleEntity>(values: [async, useStrings, useOptions]);
        using var db = SingleEntityDbContext.Create(collection,
            b =>
            {
                _ = useStrings
                    ? b.Entity(typeof(SimpleEntity).FullName!)
                        .OwnsOne(typeof(NestedEntity1), "Nested")
                        .OwnsOne(typeof(NestedEntity2), "Nested")
                        .HasIndex("Doubles")
                        .IsVectorIndex(VectorSimilarity.Cosine, 2)
                    : b.Entity<SimpleEntity>()
                        .OwnsOne(e => e.Nested)
                        .OwnsOne(e => e.Nested)
                        .HasIndex(e => e.Doubles)
                        .IsVectorIndex(VectorSimilarity.Cosine, 2);
            });

        if (useOptions)
        {
            var options = new MongoDatabaseCreationOptions();
            _ = async ? await db.Database.EnsureCreatedAsync(options) : db.Database.EnsureCreated(options);
        }
        else
        {
            _ = async ? await db.Database.EnsureCreatedAsync() : db.Database.EnsureCreated();
        }

        ValidateIndex("DoublesVectorIndex", collection, "Nested.Nested.Doubles", 2, "cosine", expectedFilterPaths: null);
    }

    [AtlasTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Create_vector_index_on_nested_entity_after_EnsureCreated(bool async)
    {
        var collection = database.CreateCollection<SimpleEntity>(values: async);
        using var db = SingleEntityDbContext.Create(
            collection,
            b => b.Entity<SimpleEntity>()
                .OwnsOne(e => e.Nested)
                .OwnsOne(e => e.Nested)
                .HasIndex(e => e.Doubles)
                .IsVectorIndex(VectorSimilarity.Cosine, 2));

        var options = new MongoDatabaseCreationOptions(CreateMissingVectorIndexes: false, WaitForVectorIndexes: false);

        if (async)
        {
            await db.Database.EnsureCreatedAsync(options);

            Assert.Equal(0, GetVectorIndexCount(collection));

            await db.Database.CreateMissingVectorIndexesAsync();
            await db.Database.WaitForVectorIndexesAsync();
        }
        else
        {
            db.Database.EnsureCreated(options);

            Assert.Equal(0, GetVectorIndexCount(collection));

            db.Database.CreateMissingVectorIndexes();
            db.Database.WaitForVectorIndexes();
        }

        ValidateIndex("DoublesVectorIndex", collection, "Nested.Nested.Doubles", 2, "cosine", expectedFilterPaths: null);
    }

#if !EF8 // HasIndex with name on owned types was accidentally missing in EF8

    [AtlasTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Indexes_can_be_created_individually(bool async)
    {
        var collection = database.CreateCollection<SimpleEntity>(values: async);
        using var db = SingleEntityDbContext.Create(
            collection,
            b => b.Entity<SimpleEntity>(b =>
            {
                b.HasIndex(e => e.Filter1, "I1");
                b.HasIndex(e => e.Floats, "VI1").IsVectorIndex(VectorSimilarity.DotProduct, 4);
                b.OwnsOne(e => e.Nested, b =>
                {
                    b.HasIndex(e => e.FilterN1, "I2");
                    b.OwnsOne(e => e.Nested, b =>
                    {
                        b.HasIndex(e => e.FilterN2, "I3");
                        b.HasIndex(e => e.Doubles, "VI2").IsVectorIndex(VectorSimilarity.Cosine, 2);
                    });
                });
            }));

        var options = new MongoDatabaseCreationOptions(CreateMissingVectorIndexes: false, CreateMissingIndexes: false);
        var model = db.GetService<IDesignTimeModel>().Model;
        var root = model.FindEntityType(typeof(SimpleEntity))!;
        var nested1 = model.FindEntityType(typeof(NestedEntity1))!;
        var nested2 = model.FindEntityType(typeof(NestedEntity2))!;

        if (async)
        {
            await db.Database.EnsureCreatedAsync(options);
            Assert.Equal(1, GetIndexCount(collection));
            Assert.Equal(0, GetVectorIndexCount(collection));

            await db.Database.CreateIndexAsync(IndexWithName(root, "I1"));
            Assert.Equal(2, GetIndexCount(collection));
            Assert.Equal(0, GetVectorIndexCount(collection));

            await db.Database.CreateIndexAsync(IndexWithName(root, "VI1"));
            Assert.Equal(2, GetIndexCount(collection));
            Assert.Equal(1, GetVectorIndexCount(collection));

            await db.Database.CreateIndexAsync(IndexWithName(nested1, "I2"));
            Assert.Equal(3, GetIndexCount(collection));
            Assert.Equal(1, GetVectorIndexCount(collection));

            await db.Database.CreateIndexAsync(IndexWithName(nested2, "I3"));
            Assert.Equal(4, GetIndexCount(collection));
            Assert.Equal(1, GetVectorIndexCount(collection));

            await db.Database.CreateIndexAsync(IndexWithName(nested2, "VI2"));
            Assert.Equal(4, GetIndexCount(collection));
            Assert.Equal(2, GetVectorIndexCount(collection));
        }
        else
        {
            db.Database.EnsureCreated(options);
            Assert.Equal(1, GetIndexCount(collection));
            Assert.Equal(0, GetVectorIndexCount(collection));

            db.Database.CreateIndex(IndexWithName(root, "I1"));
            Assert.Equal(2, GetIndexCount(collection));
            Assert.Equal(0, GetVectorIndexCount(collection));

            db.Database.CreateIndex(IndexWithName(root, "VI1"));
            Assert.Equal(2, GetIndexCount(collection));
            Assert.Equal(1, GetVectorIndexCount(collection));

            db.Database.CreateIndex(IndexWithName(nested1, "I2"));
            Assert.Equal(3, GetIndexCount(collection));
            Assert.Equal(1, GetVectorIndexCount(collection));

            db.Database.CreateIndex(IndexWithName(nested2, "I3"));
            Assert.Equal(4, GetIndexCount(collection));
            Assert.Equal(1, GetVectorIndexCount(collection));

            db.Database.CreateIndex(IndexWithName(nested2, "VI2"));
            Assert.Equal(4, GetIndexCount(collection));
            Assert.Equal(2, GetVectorIndexCount(collection));
        }

        static IIndex IndexWithName(IEntityType entityType, string name)
        {
            return entityType.GetIndexes().Single(i => i.Name == name);
        }
    }

#endif

    [AtlasTheory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task Create_vector_index_with_name(bool async, bool useStrings)
    {
        var collection = database.CreateCollection<SimpleEntity>(values: [async, useStrings]);
        using var db = SingleEntityDbContext.Create(collection,
            b =>
            {
                _ = useStrings
                    ? b.Entity(typeof(SimpleEntity).FullName!)
                        .HasIndex(["Floats"], "MyVI")
                        .IsVectorIndex(VectorSimilarity.Euclidean, 8)
                    : b.Entity<SimpleEntity>()
                        .HasIndex(e => e.Floats, "MyVI")
                        .IsVectorIndex(VectorSimilarity.Euclidean, 8);
            });

        _ = async ? await db.Database.EnsureCreatedAsync() : db.Database.EnsureCreated();

        ValidateIndex("MyVI", collection, "Floats", 8, "euclidean", expectedFilterPaths: null);
    }

#if !EF8 // HasIndex with name on owned types was accidentally missing in EF8

    [AtlasTheory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task Create_vector_index_with_name_on_nested_entity(bool async, bool useStrings)
    {
        var collection = database.CreateCollection<SimpleEntity>(values: [async, useStrings]);
        using var db = SingleEntityDbContext.Create(collection,
            b =>
            {
                _ = useStrings
                    ? b.Entity(typeof(SimpleEntity).FullName!)
                        .OwnsOne(typeof(NestedEntity1), "Nested")
                        .OwnsOne(typeof(NestedEntity2), "Nested")
                        .HasIndex(["Doubles"], "AfterEight")
                        .IsVectorIndex(VectorSimilarity.Euclidean, 8)
                    : b.Entity<SimpleEntity>()
                        .OwnsOne(e => e.Nested)
                        .OwnsOne(e => e.Nested)
                        .HasIndex(e => e.Doubles, "AfterEight")
                        .IsVectorIndex(VectorSimilarity.Euclidean, 8);
            });

        _ = async ? await db.Database.EnsureCreatedAsync() : db.Database.EnsureCreated();

        ValidateIndex("AfterEight", collection, "Nested.Nested.Doubles", 8, "euclidean", expectedFilterPaths: null);
    }

#endif

    [AtlasTheory]
    [InlineData(false, false, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, true)]
    [InlineData(true, true, true)]
    public async Task Create_vector_index_with_options(bool async, bool useStrings, bool useElementNames)
    {
        var collection = database.CreateCollection<SimpleEntity>(values: [async, useStrings, useElementNames]);
        using var db = SingleEntityDbContext.Create(collection,
            b =>
            {
                _ = useStrings
                    ? b.Entity(typeof(SimpleEntity).FullName!)
                        .HasIndex("Floats")
                        .IsVectorIndex(VectorSimilarity.DotProduct, 4)
                        .HasQuantization(VectorQuantization.Scalar)
                        .HasEdgeOptions(32, 1600)
                        .AllowsFiltersOn("Filter1")
                        .AllowsFiltersOn("Filter2")
                        .AllowsFiltersOn("Filter3")
                    : b.Entity<SimpleEntity>()
                        .HasIndex(e => e.Floats)
                        .IsVectorIndex(VectorSimilarity.DotProduct, 4)
                        .HasQuantization(VectorQuantization.Scalar)
                        .HasEdgeOptions(32, 1600)
                        .AllowsFiltersOn(e => e.Filter1)
                        .AllowsFiltersOn(e => e.Filter2)
                        .AllowsFiltersOn(e => e.Filter3);

                if (useElementNames)
                {
                    b.Entity<SimpleEntity>(b =>
                    {
                        b.Property(e => e.Filter1).HasElementName("filter_1");
                        b.Property(e => e.Filter2).HasElementName("filter_2");
                        b.Property(e => e.Filter3).HasElementName("filter_3");
                    });
                }
            });

        _ = async ? await db.Database.EnsureCreatedAsync() : db.Database.EnsureCreated();

        var index = ValidateIndex(
            "FloatsVectorIndex", collection, "Floats", 4, "dotProduct",
            useElementNames ? ["filter_1", "filter_2", "filter_3"] : ["Filter1", "Filter2", "Filter3"]);

        var field = index["latestDefinition"]["fields"][0];
        Assert.Equal("scalar", field["quantization"].AsString);
        Assert.Equal(32, field["hnswOptions"]["maxEdges"].AsInt32);
        Assert.Equal(1600, field["hnswOptions"]["numEdgeCandidates"].AsInt32);
    }

    [AtlasTheory]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, true)]
    public async Task Create_vector_index_with_options_on_nested_entity(bool async, bool useStrings, bool useElementNames)
    {
        var collection = database.CreateCollection<SimpleEntity>(values: [async, useStrings, useElementNames]);
        using var db = SingleEntityDbContext.Create(collection,
            b =>
            {
                _ = useStrings
                    ? b.Entity(typeof(SimpleEntity).FullName!)
                        .OwnsOne(typeof(NestedEntity1), "Nested")
                        .HasIndex("Floats")
                        .IsVectorIndex(VectorSimilarity.DotProduct, 4)
                        .HasQuantization(VectorQuantization.Scalar)
                        .HasEdgeOptions(32, 1600)
                        .AllowsFiltersOn("FilterN1")
                        .AllowsFiltersOn("Nested.FilterN2")
                    : b.Entity<SimpleEntity>()
                        .OwnsOne(e => e.Nested)
                        .HasIndex(e => e.Floats)
                        .IsVectorIndex(VectorSimilarity.DotProduct, 4)
                        .HasQuantization(VectorQuantization.Scalar)
                        .HasEdgeOptions(32, 1600)
                        .AllowsFiltersOn(e => e.FilterN1)
                        .AllowsFiltersOn(e => e.Nested.FilterN2);

                if (useElementNames)
                {
                    b.Entity<SimpleEntity>().OwnsOne(e => e.Nested, b =>
                    {
                        b.HasElementName("nest1");
                        b.Property(e => e.FilterN1).HasElementName("fn1");
                        b.OwnsOne(e => e.Nested, b =>
                        {
                            b.HasElementName("nest2");
                            b.Property(e => e.FilterN2).HasElementName("fn2");
                        });
                    });
                }
            });

        _ = async ? await db.Database.EnsureCreatedAsync() : db.Database.EnsureCreated();

        var index = ValidateIndex(
            "FloatsVectorIndex",
            collection,
            useElementNames ? "nest1.Floats" : "Nested.Floats",
            4,
            "dotProduct",
            useElementNames ? ["nest1.fn1", "nest1.nest2.fn2"] : ["Nested.FilterN1", "Nested.Nested.FilterN2"]);

        var field = index["latestDefinition"]["fields"][0];
        Assert.Equal("scalar", field["quantization"].AsString);
        Assert.Equal(32, field["hnswOptions"]["maxEdges"].AsInt32);
        Assert.Equal(1600, field["hnswOptions"]["numEdgeCandidates"].AsInt32);
    }

    [AtlasTheory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task Create_vector_index_with_options_and_name(bool async, bool useStrings)
    {
        var collection = database.CreateCollection<SimpleEntity>(values: [async, useStrings]);
        using var db = SingleEntityDbContext.Create(collection,
            b =>
            {
                _ = useStrings
                    ? b.Entity(typeof(SimpleEntity).FullName!)
                        .HasIndex(["Floats"], "Shadowfell")
                        .IsVectorIndex(VectorSimilarity.DotProduct, 8)
                        .AllowsFiltersOn("Filter1")
                        .AllowsFiltersOn("Filter3")
                        .HasQuantization(VectorQuantization.Binary)
                        .HasEdgeOptions(32, 200)
                    : b.Entity<SimpleEntity>()
                        .HasIndex(e => e.Floats, "Shadowfell")
                        .IsVectorIndex(VectorSimilarity.DotProduct, 8)
                        .AllowsFiltersOn(e => e.Filter1)
                        .AllowsFiltersOn(e => e.Filter3)
                        .HasQuantization(VectorQuantization.Binary)
                        .HasEdgeOptions(32, 200);
            });

        _ = async ? await db.Database.EnsureCreatedAsync() : db.Database.EnsureCreated();

        var index = ValidateIndex("Shadowfell", collection, "Floats", 8, "dotProduct", ["Filter1", "Filter3"]);

        var field = index["latestDefinition"]["fields"][0];
        Assert.Equal("binary", field["quantization"].AsString);
        Assert.Equal(32, field["hnswOptions"]["maxEdges"].AsInt32);
        Assert.Equal(200, field["hnswOptions"]["numEdgeCandidates"].AsInt32);
    }

#if !EF8 // HasIndex with name on owned types was accidentally missing in EF8

    [AtlasTheory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task Create_vector_index_with_options_and_name_on_nested_entity(bool async, bool useStrings)
    {
        var collection = database.CreateCollection<SimpleEntity>(values: [async, useStrings]);
        using var db = SingleEntityDbContext.Create(collection,
            b =>
            {
                _ = useStrings
                    ? b.Entity(typeof(SimpleEntity).FullName!)
                        .OwnsOne(typeof(NestedEntity1), "Nested")
                        .OwnsOne(typeof(NestedEntity2), "Nested")
                        .HasIndex(["Doubles"], "Shadowfell")
                        .IsVectorIndex(VectorSimilarity.DotProduct, 4)
                        .HasQuantization(VectorQuantization.Scalar)
                        .HasEdgeOptions(32, 1600)
                        .AllowsFiltersOn("FilterN2")
                    : b.Entity<SimpleEntity>()
                        .OwnsOne(e => e.Nested)
                        .OwnsOne(e => e.Nested)
                        .HasIndex(e => e.Doubles, "Shadowfell")
                        .IsVectorIndex(VectorSimilarity.DotProduct, 4)
                        .HasQuantization(VectorQuantization.Scalar)
                        .HasEdgeOptions(32, 1600)
                        .AllowsFiltersOn(e => e.FilterN2);
            });

        _ = async ? await db.Database.EnsureCreatedAsync() : db.Database.EnsureCreated();

        var index = ValidateIndex("Shadowfell", collection, "Nested.Nested.Doubles", 4, "dotProduct", ["Nested.Nested.FilterN2"]);

        var field = index["latestDefinition"]["fields"][0];
        Assert.Equal("scalar", field["quantization"].AsString);
        Assert.Equal(32, field["hnswOptions"]["maxEdges"].AsInt32);
        Assert.Equal(1600, field["hnswOptions"]["numEdgeCandidates"].AsInt32);
    }

#endif

    [AtlasTheory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task Create_vector_index_with_options_and_name_using_nested_builder(bool async, bool useStrings)
    {
        var collection = database.CreateCollection<SimpleEntity>(values: [async, useStrings]);
        using var db = SingleEntityDbContext.Create(collection,
            b =>
            {
                _ = useStrings
                    ? b.Entity(typeof(SimpleEntity).FullName!)
                        .HasIndex(["Floats"], "Shadowfell")
                        .IsVectorIndex(VectorSimilarity.DotProduct, 8,
                            b =>
                            {
                                b.AllowsFiltersOn("Filter1");
                                b.AllowsFiltersOn("Filter3");
                                b.HasQuantization(VectorQuantization.Binary);
                                b.HasEdgeOptions(32, 200);
                            })
                    : b.Entity<SimpleEntity>()
                        .HasIndex(e => e.Floats, "Shadowfell")
                        .IsVectorIndex(VectorSimilarity.DotProduct, 8,
                            b =>
                            {
                                b.AllowsFiltersOn(e => e.Filter1);
                                b.AllowsFiltersOn(e => e.Filter3);
                                b.HasQuantization(VectorQuantization.Binary);
                                b.HasEdgeOptions(32, 200);

                            });
            });

        _ = async ? await db.Database.EnsureCreatedAsync() : db.Database.EnsureCreated();

        var index = ValidateIndex("Shadowfell", collection, "Floats", 8, "dotProduct", ["Filter1", "Filter3"]);

        var field = index["latestDefinition"]["fields"][0];
        Assert.Equal("binary", field["quantization"].AsString);
        Assert.Equal(32, field["hnswOptions"]["maxEdges"].AsInt32);
        Assert.Equal(200, field["hnswOptions"]["numEdgeCandidates"].AsInt32);
    }

#if !EF8 // HasIndex with name on owned types was accidentally missing in EF8

    [AtlasTheory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task Create_vector_index_with_options_and_name_on_nested_entity_using_nested_builder(bool async, bool useStrings)
    {
        var collection = database.CreateCollection<SimpleEntity>(values: [async, useStrings]);
        using var db = SingleEntityDbContext.Create(collection,
            b =>
            {
                _ = useStrings
                    ? b.Entity(typeof(SimpleEntity).FullName!)
                        .OwnsOne(typeof(NestedEntity1), "Nested")
                        .OwnsOne(typeof(NestedEntity2), "Nested")
                        .HasIndex(["Doubles"], "Shadowfell")
                        .IsVectorIndex(VectorSimilarity.DotProduct, 4, b =>
                        {
                            b.HasQuantization(VectorQuantization.Scalar);
                            b.HasEdgeOptions(32, 1600);
                            b.AllowsFiltersOn("FilterN2");

                        })
                    : b.Entity<SimpleEntity>()
                        .OwnsOne(e => e.Nested)
                        .OwnsOne(e => e.Nested)
                        .HasIndex(e => e.Doubles, "Shadowfell")
                        .IsVectorIndex(VectorSimilarity.DotProduct, 4,
                            b =>
                            {
                                b.HasQuantization(VectorQuantization.Scalar);
                                b.HasEdgeOptions(32, 1600);
                                b.AllowsFiltersOn(e => e.FilterN2);
                            });
            });

        _ = async ? await db.Database.EnsureCreatedAsync() : db.Database.EnsureCreated();

        var index = ValidateIndex("Shadowfell", collection, "Nested.Nested.Doubles", 4, "dotProduct", ["Nested.Nested.FilterN2"]);

        var field = index["latestDefinition"]["fields"][0];
        Assert.Equal("scalar", field["quantization"].AsString);
        Assert.Equal(32, field["hnswOptions"]["maxEdges"].AsInt32);
        Assert.Equal(1600, field["hnswOptions"]["numEdgeCandidates"].AsInt32);
    }

#endif

    [AtlasTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CreateMissingVectorIndexes_detects_vector_index_on_second_owned_entity(bool async)
    {
        var collection = database.CreateCollection<EntityWithTwoOwnedTypes>(values: async);
        using var db = SingleEntityDbContext.Create(collection,
            b => b.Entity<EntityWithTwoOwnedTypes>(b =>
            {
                b.OwnsOne(e => e.First);
                b.OwnsOne(e => e.Second)
                    .HasIndex(e => e.Doubles)
                    .IsVectorIndex(VectorSimilarity.Cosine, 2);
            }));

        var options = new MongoDatabaseCreationOptions(CreateMissingVectorIndexes: false, WaitForVectorIndexes: false);
        var bsonCollection = database.GetCollection<BsonDocument>(collection.CollectionNamespace);

        if (async)
        {
            await db.Database.EnsureCreatedAsync(options);
            Assert.Empty(bsonCollection.SearchIndexes.List().ToList());

            await db.Database.CreateMissingVectorIndexesAsync();
            await db.Database.WaitForVectorIndexesAsync();
        }
        else
        {
            db.Database.EnsureCreated(options);
            Assert.Empty(bsonCollection.SearchIndexes.List().ToList());

            db.Database.CreateMissingVectorIndexes();
            db.Database.WaitForVectorIndexes();
        }

        var indexes = bsonCollection.SearchIndexes.List().ToList();
        var index = Assert.Single(indexes);
        var fields = index["latestDefinition"]["fields"].AsBsonArray;
        Assert.Equal("DoublesVectorIndex", index["name"].AsString);
        Assert.Equal("vector", fields[0]["type"].AsString);
        Assert.Equal("Second.Doubles", fields[0]["path"].AsString);
        Assert.Equal(2, fields[0]["numDimensions"].AsInt32);
        Assert.Equal("cosine", fields[0]["similarity"].AsString);
    }

    [AtlasTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CreateMissingVectorIndexes_detects_vector_indexes_on_multiple_owned_entities(bool async)
    {
        var collection = database.CreateCollection<EntityWithTwoOwnedTypes>(values: async);
        using var db = SingleEntityDbContext.Create(collection,
            b => b.Entity<EntityWithTwoOwnedTypes>(b =>
            {
                b.OwnsOne(e => e.First)
                    .HasIndex(e => e.Floats)
                    .IsVectorIndex(VectorSimilarity.DotProduct, 4);
                b.OwnsOne(e => e.Second)
                    .HasIndex(e => e.Doubles)
                    .IsVectorIndex(VectorSimilarity.Cosine, 2);
            }));

        var options = new MongoDatabaseCreationOptions(CreateMissingVectorIndexes: false, WaitForVectorIndexes: false);
        var bsonCollection = database.GetCollection<BsonDocument>(collection.CollectionNamespace);

        if (async)
        {
            await db.Database.EnsureCreatedAsync(options);
            Assert.Empty(bsonCollection.SearchIndexes.List().ToList());

            await db.Database.CreateMissingVectorIndexesAsync();
            await db.Database.WaitForVectorIndexesAsync();
        }
        else
        {
            db.Database.EnsureCreated(options);
            Assert.Empty(bsonCollection.SearchIndexes.List().ToList());

            db.Database.CreateMissingVectorIndexes();
            db.Database.WaitForVectorIndexes();
        }

        var indexes = bsonCollection.SearchIndexes.List().ToList();
        Assert.Equal(2, indexes.Count);

        var floatsIndex = indexes.Single(i => i["name"].AsString == "FloatsVectorIndex");
        var floatsFields = floatsIndex["latestDefinition"]["fields"].AsBsonArray;
        Assert.Equal("vector", floatsFields[0]["type"].AsString);
        Assert.Equal("First.Floats", floatsFields[0]["path"].AsString);
        Assert.Equal(4, floatsFields[0]["numDimensions"].AsInt32);
        Assert.Equal("dotProduct", floatsFields[0]["similarity"].AsString);

        var doublesIndex = indexes.Single(i => i["name"].AsString == "DoublesVectorIndex");
        var doublesFields = doublesIndex["latestDefinition"]["fields"].AsBsonArray;
        Assert.Equal("vector", doublesFields[0]["type"].AsString);
        Assert.Equal("Second.Doubles", doublesFields[0]["path"].AsString);
        Assert.Equal(2, doublesFields[0]["numDimensions"].AsInt32);
        Assert.Equal("cosine", doublesFields[0]["similarity"].AsString);
    }

    [AtlasTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CreateMissingVectorIndexes_detects_vector_index_on_third_of_three_owned_entities(bool async)
    {
        var collection = database.CreateCollection<EntityWithThreeOwnedTypes>(values: async);
        using var db = SingleEntityDbContext.Create(collection,
            b => b.Entity<EntityWithThreeOwnedTypes>(b =>
            {
                b.OwnsOne(e => e.First);
                b.OwnsOne(e => e.Second);
                b.OwnsOne(e => e.Third)
                    .HasIndex(e => e.Embeddings)
                    .IsVectorIndex(VectorSimilarity.Euclidean, 3);
            }));

        var options = new MongoDatabaseCreationOptions(CreateMissingVectorIndexes: false, WaitForVectorIndexes: false);
        var bsonCollection = database.GetCollection<BsonDocument>(collection.CollectionNamespace);

        if (async)
        {
            await db.Database.EnsureCreatedAsync(options);
            Assert.Empty(bsonCollection.SearchIndexes.List().ToList());

            await db.Database.CreateMissingVectorIndexesAsync();
            await db.Database.WaitForVectorIndexesAsync();
        }
        else
        {
            db.Database.EnsureCreated(options);
            Assert.Empty(bsonCollection.SearchIndexes.List().ToList());

            db.Database.CreateMissingVectorIndexes();
            db.Database.WaitForVectorIndexes();
        }

        var indexes = bsonCollection.SearchIndexes.List().ToList();
        var index = Assert.Single(indexes);
        var fields = index["latestDefinition"]["fields"].AsBsonArray;
        Assert.Equal("EmbeddingsVectorIndex", index["name"].AsString);
        Assert.Equal("vector", fields[0]["type"].AsString);
        Assert.Equal("Third.Embeddings", fields[0]["path"].AsString);
        Assert.Equal(3, fields[0]["numDimensions"].AsInt32);
        Assert.Equal("euclidean", fields[0]["similarity"].AsString);
    }

    class EntityWithTwoVectorPanels
    {
        public Guid Id { get; set; }
        public VectorPanel Front { get; set; }
        public VectorPanel Back { get; set; }
    }

    class VectorPanel
    {
        public float[] Vec { get; set; }
    }

    [AtlasTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Vector_indexes_on_same_named_properties_of_two_owned_types_are_both_created(bool async)
    {
        var collection = database.CreateCollection<EntityWithTwoVectorPanels>(values: async);
        using var db = SingleEntityDbContext.Create(collection,
            mb => mb.Entity<EntityWithTwoVectorPanels>(b =>
            {
                b.OwnsOne(e => e.Front, o => o.HasIndex(x => x.Vec).IsVectorIndex(VectorSimilarity.Cosine, 2));
                b.OwnsOne(e => e.Back, o => o.HasIndex(x => x.Vec).IsVectorIndex(VectorSimilarity.Cosine, 2));
            }));

        _ = async ? await db.Database.EnsureCreatedAsync() : db.Database.EnsureCreated();

        var indexes = database.GetCollection<BsonDocument>(collection.CollectionNamespace).SearchIndexes.List().ToList();
        Assert.Equal(
            ["Back.Vec", "Front.Vec"],
            indexes.Select(i => i["latestDefinition"]["fields"][0]["path"].AsString).Order(StringComparer.Ordinal));
    }

    [AtlasTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WaitForVectorIndexes_throws_when_the_timeout_expires(bool async)
    {
        var collection = database.CreateCollection<SimpleEntity>(values: async);
        using var db = SingleEntityDbContext.Create(collection,
            b => b.Entity<SimpleEntity>().HasIndex(e => e.Floats).IsVectorIndex(VectorSimilarity.Cosine, 2));

        db.Database.EnsureCreated(new MongoDatabaseCreationOptions(WaitForVectorIndexes: false));

        var exception = async
            ? await Assert.ThrowsAsync<InvalidOperationException>(
                () => db.Database.WaitForVectorIndexesAsync(TimeSpan.FromTicks(1)))
            : Assert.Throws<InvalidOperationException>(
                () => db.Database.WaitForVectorIndexes(TimeSpan.FromTicks(1)));

        Assert.StartsWith("Index creation timed out.", exception.Message);
    }

    // A zero timeout means no timeout. It used to throw only west of UTC, so run with TZ=America/New_York to check that.
    [AtlasTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WaitForVectorIndexes_accepts_a_zero_timeout(bool async)
    {
        var collection = database.CreateCollection<SimpleEntity>(values: async);
        using var db = SingleEntityDbContext.Create(collection,
            b => b.Entity<SimpleEntity>().HasIndex(e => e.Floats).IsVectorIndex(VectorSimilarity.Cosine, 2));

        db.Database.EnsureCreated(new MongoDatabaseCreationOptions(WaitForVectorIndexes: false));

        if (async)
        {
            await db.Database.WaitForVectorIndexesAsync(TimeSpan.Zero);
        }
        else
        {
            db.Database.WaitForVectorIndexes(TimeSpan.Zero);
        }

        ValidateIndex("FloatsVectorIndex", collection, "Floats", 2, "cosine", expectedFilterPaths: null);
    }

    [AtlasTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Indexes_sharing_one_options_instance_are_all_created(bool async)
    {
        var collection = database.CreateCollection<SimpleEntity>(values: async);
        var options = new CreateIndexOptions<BsonDocument> { Sparse = true };
        using var db = SingleEntityDbContext.Create(collection,
            mb => mb.Entity<SimpleEntity>(b =>
            {
                b.HasIndex(e => e.Filter1).HasCreateIndexOptions(options);
                b.HasIndex(e => e.Filter2).HasCreateIndexOptions(options);
            }));

        _ = async ? await db.Database.EnsureCreatedAsync() : db.Database.EnsureCreated();

        var names = database.GetCollection<BsonDocument>(collection.CollectionNamespace).Indexes.List().ToList()
            .Select(i => i["name"].AsString).ToList();
        Assert.Contains("Filter1_1", names);
        Assert.Contains("Filter2_1", names);
    }

    private int GetIndexCount(IMongoCollection<SimpleEntity> collection)
        => database.GetCollection<BsonDocument>(collection.CollectionNamespace).Indexes.List().ToList().Count;

    private int GetVectorIndexCount(IMongoCollection<SimpleEntity> collection)
        => database.GetCollection<BsonDocument>(collection.CollectionNamespace).SearchIndexes.List().ToList().Count;

    private BsonDocument ValidateIndex(string indexName, IMongoCollection<SimpleEntity> collection, string? expectedPath,
        int expectedDimensions, string? expectedSimilarity, List<string>? expectedFilterPaths)
    {
        var indexes = database.GetCollection<BsonDocument>(collection.CollectionNamespace).SearchIndexes.List().ToList();
        var index = indexes.Single(i => i["name"].AsString == indexName);

        var fields = index["latestDefinition"]["fields"].AsBsonArray;

        Assert.Equal("READY", index["status"].AsString);
        Assert.True(index["queryable"].AsBoolean);

        var field = fields[0];
        Assert.Equal("vector", field["type"].AsString);
        Assert.Equal(expectedPath, field["path"].AsString);
        Assert.Equal(expectedDimensions, field["numDimensions"].AsInt32);
        Assert.Equal(expectedSimilarity, field["similarity"].AsString);

        if (expectedFilterPaths != null)
        {
            Assert.Equal(expectedFilterPaths.Count, fields.Count - 1);
            for (var i = 1; i < expectedFilterPaths.Count; i++)
            {
                Assert.Equal(expectedFilterPaths[i - 1], fields[i]["path"].AsString);
            }
        }
        else
        {
            Assert.Single(fields);
        }

        return index;
    }

    [AtlasTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Query_throws_for_vector_index_specified_but_missing(bool async)
    {
        var collection = database.CreateCollection<SimpleEntity>(values: async);
        using var db = SingleEntityDbContext.Create(collection, b => b.Entity<SimpleEntity>().Ignore(e => e.Nested));

        db.Database.EnsureCreated();

        var queryable = db.Set<SimpleEntity>()
            .VectorSearch(e => e.Floats, new[] { 0.33f, -0.52f }, 2, new() { IndexName = "MissingIndex" });

        Assert.Contains(
            "An error was generated for warning 'Microsoft.EntityFrameworkCore.Query.VectorSearchNeedsIndex': A vector query for " +
            "'SimpleEntity.Floats' could not be executed because the vector index for this query could not be found. " +
            "Use 'HasIndex' on the EF model builder to specify the index, or disable this warning if you have created your " +
            "MongoDB indexes outside of EF Core. This exception can be suppressed or logged by passing event ID " +
            "'MongoEventId.VectorSearchNeedsIndex' to the 'ConfigureWarnings' method in 'DbContext.OnConfiguring' or 'AddDbContext'.",
            (await Assert.ThrowsAsync<InvalidOperationException>(
                async () => _ = async ? await queryable.ToListAsync() : queryable.ToList())).Message);
    }

    [AtlasTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Query_throws_for_vector_index_specified_but_different(bool async)
    {
        var collection = database.CreateCollection<SimpleEntity>(values: async);
        using var db = SingleEntityDbContext.Create(collection,
            b =>
            {
                b.Entity<SimpleEntity>().HasIndex(e => e.Floats, "Slarti")
                    .IsVectorIndex(VectorSimilarity.DotProduct, 8)
                    .HasQuantization(VectorQuantization.Binary)
                    .HasEdgeOptions(32, 200);

                b.Entity<SimpleEntity>().Ignore(e => e.Nested);
            });

        db.Database.EnsureCreated();

        var queryable = db.Set<SimpleEntity>()
            .VectorSearch(e => e.Floats, new[] { 0.33f, -0.52f }, 2, new() { IndexName = "MissingIndex" });

        Assert.Contains(
            "An error was generated for warning 'Microsoft.EntityFrameworkCore.Query.VectorSearchNeedsIndex': A vector query for " +
            "'SimpleEntity.Floats' could not be executed because the vector index for this query could not be found. " +
            "Use 'HasIndex' on the EF model builder to specify the index, or disable this warning if you have created your " +
            "MongoDB indexes outside of EF Core. This exception can be suppressed or logged by passing event ID " +
            "'MongoEventId.VectorSearchNeedsIndex' to the 'ConfigureWarnings' method in 'DbContext.OnConfiguring' or 'AddDbContext'.",
            (await Assert.ThrowsAsync<InvalidOperationException>(
                async () => _ = async ? await queryable.ToListAsync() : queryable.ToList())).Message);
    }

    [AtlasTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Query_throws_for_no_vector_index_when_not_specified(bool async)
    {
        var collection = database.CreateCollection<SimpleEntity>(values: async);
        using var db = SingleEntityDbContext.Create(collection, b => b.Entity<SimpleEntity>().Ignore(e => e.Nested));

        db.Database.EnsureCreated();

        var queryable = db.Set<SimpleEntity>().VectorSearch(e => e.Floats, new[] { 0.33f, -0.52f }, 2);

        Assert.Contains(
            "A vector query for 'SimpleEntity.Floats' could not be executed because the vector " +
            "index for this query could not be found. Use 'HasIndex' on the EF model builder to specify the index, or " +
            "specify the index name in the call to 'VectorQuery' if indexes are being managed outside of EF Core.",
            (await Assert.ThrowsAsync<InvalidOperationException>(
                async () => _ = async ? await queryable.ToListAsync() : queryable.ToList())).Message);
    }

    [AtlasTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Query_throws_for_multiple_vector_indexes_when_not_specified(bool async)
    {
        var collection = database.CreateCollection<SimpleEntity>(values: async);
        using var db = SingleEntityDbContext.Create(collection,
            b =>
            {
                b.Entity<SimpleEntity>(b =>
                {
                    b.HasIndex(e => e.Floats, "Slarti")
                        .IsVectorIndex(VectorSimilarity.DotProduct, 8)
                        .HasQuantization(VectorQuantization.Binary)
                        .HasEdgeOptions(32, 200);

                    b.HasIndex(e => e.Floats, "Bartfast")
                        .IsVectorIndex(VectorSimilarity.Euclidean, 4)
                        .HasQuantization(VectorQuantization.Scalar);

                    b.Ignore(e => e.Nested);
                });
            });

        db.Database.EnsureCreated();

        var queryable = db.Set<SimpleEntity>().VectorSearch(e => e.Floats, new[] { 0.33f, -0.52f }, 2);

        Assert.Contains(
            "A vector query for 'SimpleEntity.Floats' could not be executed because multiple vector indexes are defined",
            (await Assert.ThrowsAsync<InvalidOperationException>(
                async () => _ = async ? await queryable.ToListAsync() : queryable.ToList())).Message);
    }

    [AtlasTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Query_does_not_throw_when_multiple_vector_indexes_but_one_specified(bool async)
    {
        var collection = database.CreateCollection<SimpleEntity>(values: async);
        using var db = SingleEntityDbContext.Create(collection,
            b =>
            {
                b.Entity<SimpleEntity>(b =>
                {
                    b.HasIndex(e => e.Floats, "Slarti").IsVectorIndex(VectorSimilarity.DotProduct, 2);
                    b.HasIndex(e => e.Floats, "Bartfast").IsVectorIndex(VectorSimilarity.Euclidean, 2);
                    b.Ignore(e => e.Nested);
                });
            });

        var creationOptions = new MongoDatabaseCreationOptions(CreateMissingVectorIndexes: false, WaitForVectorIndexes: false);
        _ = async ? await db.Database.EnsureCreatedAsync(creationOptions) : db.Database.EnsureCreated(creationOptions);

        // Filter1 is required; leaving it unset persists a BSON null, which the materializer rejects. Set it since
        // this test isn't about Filter1.
        db.AddRange(
            new SimpleEntity { Floats = [0.36f, -0.57f], Filter1 = "" },
            new SimpleEntity { Floats = [0.31f, -0.54f], Filter1 = "" });

        if (async)
        {
            await db.SaveChangesAsync();
            await db.Database.CreateMissingVectorIndexesAsync();
            await db.Database.WaitForVectorIndexesAsync();
        }
        else
        {
            db.SaveChanges();
            db.Database.CreateMissingVectorIndexes();
            db.Database.WaitForVectorIndexes();
        }

        var query = db.Set<SimpleEntity>()
            .VectorSearch(e => e.Floats, new[] { 0.33f, -0.52f }, 4, new() { IndexName = "Bartfast" });

        Assert.Equal(2, (async ? await query.ToListAsync() : query.ToList()).Count);
    }

    [AtlasTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Query_throws_for_unmapped_member(bool async)
    {
        var collection = database.CreateCollection<SimpleEntity>(values: async);
        using var db = SingleEntityDbContext.Create(collection, b => b.Entity<SimpleEntity>().Ignore(e => e.Nested));

        db.Database.EnsureCreated();

        var queryable = db.Set<SimpleEntity>().VectorSearch(e => e.MoreFloats, new[] { 0.33f, -0.52f }, 2);

        Assert.Contains(
            "Could not create a vector query for 'SimpleEntity.MoreFloats'.",
            (await Assert.ThrowsAsync<InvalidOperationException>(
                async () => _ = async ? await queryable.ToListAsync() : queryable.ToList())).Message);
    }
}
