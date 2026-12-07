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

// Bulk operations against a TPH hierarchy. This is the case where a classification mistake destroys the
// wrong documents rather than returning the wrong rows, so it is covered explicitly.
//
// Cast<T>() is deliberately NOT admitted alongside OfType<T>() -- see ClassifyBulkSource's doc comment
// (MongoQueryableMethodTranslatingExpressionVisitor) for the canonical rationale; the test below pins that
// Cast stays rejected rather than repeating the rationale here.

#if !EF8

using System;
using System.Collections.Concurrent;
using System.Linq;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.Driver.Core.Events;
using MongoDB.EntityFrameworkCore.Diagnostics;
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.FunctionalTests.Utilities;
using Xunit;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Query;

[XUnitCollection("QueryTests")]
public class BulkOperationsInheritanceTests(TemporaryDatabaseFixture database)
    : IClassFixture<TemporaryDatabaseFixture>
{
    private abstract class Animal
    {
        public ObjectId _id { get; set; }
        public string Kind { get; set; } = null!;
        public string Name { get; set; } = null!;
    }

    private class Cat : Animal
    {
        public int Lives { get; set; }
    }

    private class Dog : Animal;

    private static void Configure(ModelBuilder mb)
        => mb.Entity<Animal>()
            .HasDiscriminator(a => a.Kind)
            .HasValue<Cat>("cat")
            .HasValue<Dog>("dog");

    private SingleEntityDbContext<Animal> CreateSeeded(string name, LoggerFactory? loggerFactory = null)
    {
        var collection = database.CreateCollection<Animal>(name);
        using (var seed = SingleEntityDbContext.Create(collection, Configure))
        {
            seed.AddRange(
                new Cat { _id = ObjectId.GenerateNewId(), Name = "Tom" },
                new Cat { _id = ObjectId.GenerateNewId(), Name = "Felix" },
                new Dog { _id = ObjectId.GenerateNewId(), Name = "Rex" });
            seed.SaveChanges();
        }

        return loggerFactory == null
            ? SingleEntityDbContext.Create(collection, Configure)
            : SingleEntityDbContext.Create(collection, loggerFactory, Configure);
    }

    [Fact]
    public void ExecuteDelete_with_OfType_deletes_only_that_type()
    {
        var (loggerFactory, spyLogger) = SpyLoggerProvider.Create();
        using var db = CreateSeeded(nameof(ExecuteDelete_with_OfType_deletes_only_that_type), loggerFactory);

        var deleted = db.Entities.OfType<Cat>().ExecuteDelete();

        Assert.Equal(2, deleted);
        Assert.Single(db.Entities);
        Assert.IsType<Dog>(db.Entities.Single());
        Assert.Contains(
            "Strategy=TwoPhase", spyLogger.GetBulkLogMessageByEventId(MongoEventId.ExecutingBulkDelete, "WriteTargets"));

        // Only the two Cats are targets: the discriminator-scoped read found 2 ids and the write acted on exactly those.
        Assert.Contains("Targets=2,", spyLogger.GetBulkLogMessageByEventId(MongoEventId.ExecutedBulkDelete, "ReadTargets"));
        var written = spyLogger.GetBulkLogMessageByEventId(MongoEventId.ExecutedBulkDelete, "WriteTargets");
        Assert.Contains("Targets=2,", written);
        Assert.Contains("Deleted=2", written);
    }

    [Fact]
    public void ExecuteUpdate_with_OfType_updates_only_that_type()
    {
        var (loggerFactory, spyLogger) = SpyLoggerProvider.Create();
        using var db = CreateSeeded(nameof(ExecuteUpdate_with_OfType_updates_only_that_type), loggerFactory);

        var updated = db.Entities.OfType<Cat>().ExecuteUpdate(s => s.SetProperty(a => a.Name, "renamed"));

        Assert.Equal(2, updated);
        Assert.Contains("Targets=2,", spyLogger.GetBulkLogMessageByEventId(MongoEventId.ExecutedBulkUpdate, "ReadTargets"));
        var written = spyLogger.GetBulkLogMessageByEventId(MongoEventId.ExecutedBulkUpdate, "WriteTargets");
        Assert.Contains("Targets=2,", written);
        Assert.Contains("Matched=2,", written);
        Assert.Equal("Rex", db.Entities.OfType<Dog>().Single().Name);
        Assert.All(db.Entities.OfType<Cat>().ToList(), c => Assert.Equal("renamed", c.Name));
    }

    // A property declared only on the derived type is a valid setter target once the source is narrowed to that type; the write is scoped
    // to the type, so the other types in the collection are untouched.
    [Fact]
    public void ExecuteUpdate_with_OfType_can_set_a_property_declared_only_on_the_derived_type()
    {
        using var db = CreateSeeded(nameof(ExecuteUpdate_with_OfType_can_set_a_property_declared_only_on_the_derived_type));

        var updated = db.Entities.OfType<Cat>().ExecuteUpdate(s => s.SetProperty(c => c.Lives, 9));

        Assert.Equal(2, updated);
        Assert.All(db.Entities.OfType<Cat>().ToList(), c => Assert.Equal(9, c.Lives));
        Assert.Equal("Rex", db.Entities.OfType<Dog>().Single().Name);
    }

    [Fact]
    public void ExecuteDelete_with_OfType_phase1_query_carries_the_discriminator_filter_on_the_wire()
    {
        // Direct evidence for the risk this task exists to guard against: phase 1 (the id-harvesting read)
        // must itself carry the { _t: ... } discriminator filter, not merely happen to return the right rows
        // in this particular seed. Observing counts/types alone (as the test above does) cannot distinguish a
        // phase 1 that filtered correctly from one that fetched every document and got lucky; watching the
        // actual aggregate command on the wire (via CommandStartedEvent, the same technique
        // ExecuteDeleteTests.cs uses) can. If TranslateOfType's shaper-type swap ever stopped reaching the
        // driver-LINQ bridge that BuildIdDocumentQuery goes through, this assertion -- not just the row counts
        // above -- would catch it.
        var collectionName = nameof(ExecuteDelete_with_OfType_phase1_query_carries_the_discriminator_filter_on_the_wire);
        var collection = database.CreateCollection<Animal>(collectionName);
        using (var seed = SingleEntityDbContext.Create(collection, Configure))
        {
            seed.AddRange(
                new Cat { _id = ObjectId.GenerateNewId(), Name = "Tom" },
                new Cat { _id = ObjectId.GenerateNewId(), Name = "Felix" },
                new Dog { _id = ObjectId.GenerateNewId(), Name = "Rex" });
            seed.SaveChanges();
        }

        var clientSettings = MongoClientSettings.FromConnectionString(database.TestServer.ConnectionString);
        var aggregateCommands = new ConcurrentBag<BsonDocument>();
        clientSettings.ClusterConfigurator += builder => builder.Subscribe<CommandStartedEvent>(e =>
        {
            if (e.CommandName == "aggregate")
            {
                // e.Command is a RawBsonDocument backed by a pooled buffer the driver reclaims once the event
                // handler returns; DeepClone materializes an ordinary BsonDocument that safely outlives it.
                aggregateCommands.Add((BsonDocument)e.Command.DeepClone());
            }
        });

        using var spyClient = new MongoClient(clientSettings);
        var spyCollection = spyClient
            .GetDatabase(database.MongoDatabase.DatabaseNamespace.DatabaseName)
            .GetCollection<Animal>(collectionName);

        using var db = SingleEntityDbContext.Create(spyCollection, Configure);

        var deleted = db.Entities.OfType<Cat>().ExecuteDelete();

        Assert.Equal(2, deleted);
        var phase1Command = Assert.Single(aggregateCommands);
        var pipeline = phase1Command["pipeline"].AsBsonArray;
        Assert.Contains(pipeline, stage => stage.AsBsonDocument.GetValue("$match", null)?.AsBsonDocument.GetValue("_t", null) == "cat");
    }

    [Fact]
    public void ExecuteUpdate_with_OfType_and_a_self_referencing_setter_is_rejected_with_a_clear_message()
    {
        // A self-referencing setter value (c => c.Name + "!") renders as a single-parameter aggregation-expression
        // lambda closed over the *queried root* entity type (Animal) -- see RenderSelfReferencingValue /
        // RebindSetterValueParameters in MongoShapedQueryCompilingExpressionVisitor, which rebind only parameters
        // whose type equals the root TSource. But EF types the setter lambdas' parameter over the queryable's
        // current element type, which OfType<Cat>() narrows to Cat, not Animal. Confirmed empirically (before the
        // BuildSetter guard this test pins) that letting this reach the renderer produces a confusing failure: a
        // TargetInvocationException wrapping a raw driver ExpressionNotSupportedException ("Expression not
        // supported: e.") from deep inside the aggregation-expression translator, with the outer EF message
        // reduced to the unhelpful "Exception has been thrown by the target of an invocation." BuildSetter now
        // rejects the combination up front with a message naming the actual limitation, before any of that runs.
        using var db = CreateSeeded(nameof(ExecuteUpdate_with_OfType_and_a_self_referencing_setter_is_rejected_with_a_clear_message));

        var ex = Assert.Throws<InvalidOperationException>(
            () => db.Entities.OfType<Cat>().ExecuteUpdate(s => s.SetProperty(c => c.Name, c => c.Name + "!")));

        Assert.Contains("cannot be combined with an 'OfType' type filter", AllMessages(ex));
    }

    [Fact]
    public void ExecuteDelete_with_Cast_is_rejected_by_the_bulk_source_classifier()
    {
        // See the file-level comment and ClassifyBulkSource's doc comment for why Cast<T>() is not admitted.
        // This test pins that it has NOT been silently admitted.
        using var db = CreateSeeded(nameof(ExecuteDelete_with_Cast_is_rejected_by_the_bulk_source_classifier));

        var ex = Assert.Throws<InvalidOperationException>(() => db.Entities.Cast<Cat>().ExecuteDelete());

        Assert.Contains("The 'Cast' operator is not supported in a bulk delete or update", AllMessages(ex));
    }

    [Fact]
    public void ExecuteDelete_with_OfType_of_the_root_type_stays_on_the_single_command_path()
    {
        // OfType<Animal>() -- the queried root type itself -- is a no-op: TranslateOfType (the read path) returns
        // its source unchanged when entityType.ClrType == resultType, so there is no discriminator filter for
        // phase 1 to reuse and nothing to gain from paying for a transaction. Without the ClassifyBulkSource guard
        // this test pins, this would needlessly be split into two phases and require a transaction -- failing
        // outright under AutoTransactionBehavior.Never or on a standalone deployment -- unlike the equivalent
        // db.Entities.ExecuteDelete(), which stays one deleteMany needing none.
        var (loggerFactory, spyLogger) = SpyLoggerProvider.Create();
        var collection = database.CreateCollection<Animal>(
            nameof(ExecuteDelete_with_OfType_of_the_root_type_stays_on_the_single_command_path));
        using (var seed = SingleEntityDbContext.Create(collection, Configure))
        {
            seed.AddRange(
                new Cat { _id = ObjectId.GenerateNewId(), Name = "Tom" },
                new Dog { _id = ObjectId.GenerateNewId(), Name = "Rex" });
            seed.SaveChanges();
        }

        using var db = SingleEntityDbContext.Create(collection, loggerFactory: loggerFactory, modelBuilderAction: Configure);

        var deleted = db.Entities.OfType<Animal>().ExecuteDelete();

        Assert.Equal(2, deleted);
        Assert.Empty(db.Entities);
        Assert.Contains("Strategy=SingleCommand", spyLogger.GetLogMessageByEventId(MongoEventId.ExecutingBulkDelete));
    }

    // A context that exposes BOTH the hierarchy root and a derived type as DbSets. This is deliberately a
    // different shape from DiscriminatorTests.MultiEntityContext, which has DbSets only for leaf types with no
    // root DbSet -- there each DbSet's entity type IS its own root, so it gets its own collection and the
    // question below never arises. Here Cat.BaseType is Animal, so MongoEntityTypeExtensions.GetCollectionName
    // maps db.Cats to the *Animals* collection, and the only thing that could keep db.Cats.ExecuteDelete()
    // from touching Dogs is a discriminator predicate that the Mongo query pipeline would have to add.
    private class RootAndDerivedDbSetContext(DbContextOptions options, string collectionName) : DbContext(options)
    {
        public DbSet<Animal> Animals { get; init; } = null!;

        public DbSet<Cat> Cats { get; init; } = null!;

        protected override void OnModelCreating(ModelBuilder mb)
        {
            base.OnModelCreating(mb);
            mb.Entity<Animal>()
                .ToCollection(collectionName)
                .HasDiscriminator(a => a.Kind)
                .HasValue<Cat>("cat")
                .HasValue<Dog>("dog");
        }
    }

    private RootAndDerivedDbSetContext CreateRootAndDerivedSeeded(string collectionName)
    {
        var options = new DbContextOptionsBuilder<RootAndDerivedDbSetContext>()
            .UseMongoDB(database.Client, database.MongoDatabase.DatabaseNamespace.DatabaseName)
            .ReplaceService<IModelCacheKeyFactory, IgnoreCacheKeyFactory>()
            .ConfigureWarnings(x => x.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning))
            .Options;

        using (var seed = new RootAndDerivedDbSetContext(options, collectionName))
        {
            seed.AddRange(
                new Cat { _id = ObjectId.GenerateNewId(), Name = "Tom" },
                new Cat { _id = ObjectId.GenerateNewId(), Name = "Felix" },
                new Dog { _id = ObjectId.GenerateNewId(), Name = "Rex" });
            seed.SaveChanges();
        }

        return new RootAndDerivedDbSetContext(options, collectionName);
    }

    [Fact]
    public void ExecuteDelete_on_a_derived_DbSet_does_not_destroy_the_rest_of_the_hierarchy()
    {
        // A derived entity type shares its root's collection (MongoEntityTypeExtensions.GetCollectionName walks
        // to the root), and MongoQueryableMethodTranslatingExpressionVisitor.CreateShapedQueryExpression adds no
        // discriminator predicate the way EF's relational visitor does -- so with no Where in the source,
        // BuildFilter would produce an empty filter and db.Cats.ExecuteDelete() would issue deleteMany({})
        // against the whole Animals collection, destroying the Dog too.
        //
        // What would have to break for this test to fail: either the derived-DbSet guard in
        // MongoShapedQueryCompilingExpressionVisitor.VisitNonQuery stops rejecting entity types with a BaseType
        // (message drift alone fails the Contains), or -- if a real discriminator filter is added later and the
        // guard is removed with it -- the filter fails to scope the delete to "cat", which the surviving-rows
        // assertions below would catch. It cannot pass vacuously: a delete that ran unfiltered leaves zero rows.
        var collectionName = nameof(ExecuteDelete_on_a_derived_DbSet_does_not_destroy_the_rest_of_the_hierarchy);
        using var db = CreateRootAndDerivedSeeded(collectionName);

        var ex = Assert.Throws<InvalidOperationException>(() => db.Cats.ExecuteDelete());
        Assert.Contains("derived entity type", AllMessages(ex));

        // Nothing was destroyed: all three documents, Dog included, are still there.
        Assert.Equal(3, db.Animals.Count());
        Assert.Single(db.Animals.ToList(), a => a is Dog);
    }

    [Fact]
    public void ExecuteUpdate_on_a_derived_DbSet_does_not_modify_the_rest_of_the_hierarchy()
    {
        // The update counterpart of the delete test above; same guard, same reasoning. What would have to break
        // for it to fail: the guard stops covering the Update kind (it is applied once, before the plan is built,
        // so a kind-specific regression is the realistic one), or a future discriminator filter fails to scope
        // the update -- caught by the assertion that Rex keeps his name.
        var collectionName = nameof(ExecuteUpdate_on_a_derived_DbSet_does_not_modify_the_rest_of_the_hierarchy);
        using var db = CreateRootAndDerivedSeeded(collectionName);

        var ex = Assert.Throws<InvalidOperationException>(
            () => db.Cats.ExecuteUpdate(s => s.SetProperty(c => c.Name, "renamed")));
        Assert.Contains("derived entity type", AllMessages(ex));

        Assert.Equal(3, db.Animals.Count());
        Assert.Equal("Rex", db.Animals.ToList().Single(a => a is Dog).Name);
    }

    [Fact]
    public void ExecuteDelete_with_an_is_predicate_deletes_only_that_type_on_the_single_command_path()
    {
        var (loggerFactory, spyLogger) = SpyLoggerProvider.Create();
        var collection = database.CreateCollection<Animal>(
            nameof(ExecuteDelete_with_an_is_predicate_deletes_only_that_type_on_the_single_command_path));
        using (var seed = SingleEntityDbContext.Create(collection, Configure))
        {
            seed.AddRange(
                new Cat { _id = ObjectId.GenerateNewId(), Name = "Tom" },
                new Dog { _id = ObjectId.GenerateNewId(), Name = "Rex" });
            seed.SaveChanges();
        }

        using var db = SingleEntityDbContext.Create(collection, loggerFactory: loggerFactory, modelBuilderAction: Configure);

        var deleted = db.Entities.Where(a => a is Cat).ExecuteDelete();

        Assert.Equal(1, deleted);
        Assert.IsType<Dog>(db.Entities.Single());
        Assert.Contains("Strategy=SingleCommand", spyLogger.GetLogMessageByEventId(MongoEventId.ExecutingBulkDelete));
    }

    // EF11 reports the translation failure details as the inner exception rather than in the message.
    private static string AllMessages(Exception exception)
        => string.Join(" ", exception.InnerException is null
            ? [exception.Message]
            : [exception.Message, AllMessages(exception.InnerException)]);
}

#endif
