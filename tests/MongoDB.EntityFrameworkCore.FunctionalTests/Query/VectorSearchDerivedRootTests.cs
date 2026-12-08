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
using Microsoft.EntityFrameworkCore.Infrastructure;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.FunctionalTests.Utilities;
using MongoDB.EntityFrameworkCore.Infrastructure;
using MongoDB.EntityFrameworkCore.Metadata;
using Xunit;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Query;

public class VectorSearchDerivedRootTests(AtlasTemporaryDatabaseFixture database)
    : IClassFixture<AtlasTemporaryDatabaseFixture>
{
    public abstract class VBase { public ObjectId Id { get; set; } public string Label { get; set; } = ""; public float[] Embedding { get; set; } = []; }
    public class VPub : VBase;
    public class VPriv : VBase;

    private class Ctx(AtlasTemporaryDatabaseFixture db, string coll, MongoQueryProvider mode)
        : DbContext(new DbContextOptionsBuilder<Ctx>()
            .UseMongoDB(db.Client, db.MongoDatabase.DatabaseNamespace.DatabaseName, b => b.UseQueryProvider(mode))
            .ReplaceService<IModelCacheKeyFactory, IgnoreCacheKeyFactory>()
            .ConfigureWarnings(x => x.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning)).Options)
    {
        public DbSet<VBase> All { get; set; } = null!;
        public DbSet<VPub> Pubs { get; set; } = null!;
        public DbSet<VPriv> Privs { get; set; } = null!;

        protected override void OnModelCreating(ModelBuilder mb)
        {
            mb.Entity<VBase>(b =>
            {
                b.ToCollection(coll);
                b.HasDiscriminator<string>("_t").HasValue<VPub>("Pub").HasValue<VPriv>("Priv");
                b.HasIndex(e => e.Embedding, "VecIndex2").IsVectorIndex(VectorSimilarity.Cosine, 2);
            });
        }
    }

    [AtlasTheory]
    [InlineData(MongoQueryProvider.DriverLinq)]
    [InlineData(MongoQueryProvider.Native)]
    [InlineData(MongoQueryProvider.NativeOnly)]
    public void Vector_search_over_derived_root_is_scoped(MongoQueryProvider mode)
    {
        var coll = "Ef503Vec" + Guid.NewGuid().ToString("N")[..8];
        using (var seed = new Ctx(database, coll, MongoQueryProvider.Native))
        {
            seed.Database.EnsureCreated(new MongoDatabaseCreationOptions(CreateMissingVectorIndexes: false, WaitForVectorIndexes: false));
            seed.All.AddRange(
                new VPub { Label = "pub", Embedding = [1f, 0.5f] },
                new VPriv { Label = "SECRET", Embedding = [1f, 0f] });
            seed.SaveChanges();
            seed.Database.CreateMissingVectorIndexes();
            seed.Database.WaitForVectorIndexes();
        }

        using var db = new Ctx(database, coll, mode);
        // $vectorSearch cannot be scoped to a derived type, so a derived root is refused rather than returning the sibling's rows.
        var ex = Assert.Throws<InvalidOperationException>(
            () => db.Pubs.VectorSearch(e => e.Embedding, new float[] { 1f, 0f }, limit: 5).Select(e => e.Label).ToList());
        Assert.Contains("derived entity type 'VPub'", ex.Message);

        // The supported spelling: search the root, then narrow by type.
        var labels = db.All.VectorSearch(e => e.Embedding, new float[] { 1f, 0f }, limit: 5).OfType<VPub>().Select(e => e.Label).ToList();
        Assert.Equal(["pub"], labels);
    }
}
