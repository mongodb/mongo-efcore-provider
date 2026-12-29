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
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using MongoDB.EntityFrameworkCore.Extensions;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Query;

public class EntityClassMapTests(TemporaryDatabaseFixture database)
    : IClassFixture<TemporaryDatabaseFixture>
{
    // Used by no other test: the driver's class map registry is process-wide, so sharing a type could make this order-dependent.
    class UnmappedEntity
    {
        public ObjectId _id { get; set; }
        public string Name { get; set; } = "";
        public int Count { get; set; }
    }

    class UnmappedEntityContext(IMongoDatabase mongoDatabase) : DbContext(
        new DbContextOptionsBuilder<UnmappedEntityContext>()
            .UseMongoDB(mongoDatabase.Client, mongoDatabase.DatabaseNamespace.DatabaseName)
            .ReplaceService<IModelCacheKeyFactory, IgnoreCacheKeyFactory>()
            .ConfigureWarnings(x => x.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning))
            .Options)
    {
        public DbSet<UnmappedEntity> Entities { get; set; } = null!;

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<UnmappedEntity>().ToCollection("unmapped_entities");
    }

    [Fact]
    public void Querying_an_entity_does_not_create_a_driver_class_map_for_it()
    {
        using (var db = new UnmappedEntityContext(database.MongoDatabase))
        {
            db.Database.AutoTransactionBehavior = AutoTransactionBehavior.Never;
            db.Entities.Add(new UnmappedEntity { Name = "a", Count = 1 });
            db.Entities.Add(new UnmappedEntity { Name = "b", Count = 2 });
            db.SaveChanges();
        }

        using (var db = new UnmappedEntityContext(database.MongoDatabase))
        {
            var result = db.Entities.Where(e => e.Count > 1).ToList();
            Assert.Equal("b", Assert.Single(result).Name);
        }

        // EF supplies its own serializer for the entity. A class map here is wasted startup work, and it freezes and registers a
        // global class map on the application's type, so a later RegisterClassMap<T> for it would throw.
        Assert.False(BsonClassMap.IsClassMapRegistered(typeof(UnmappedEntity)));
    }
}
