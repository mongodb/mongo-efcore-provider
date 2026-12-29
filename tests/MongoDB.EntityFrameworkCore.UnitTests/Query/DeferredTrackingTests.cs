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


using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking.Internal;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Query;
using MongoDB.EntityFrameworkCore.Query;
using MongoDB.EntityFrameworkCore.Query.Visitors;

namespace MongoDB.EntityFrameworkCore.UnitTests.Query;

/// <summary>
/// EF-522: EF Core 11.0.2 reads the entry <see cref="QueryContext.StartTracking"/> returns (<c>instance = entry.Entity</c>), so it must never be
/// null, although a native row's tracking is deferred. The materializers here have the shape EF Core 11.0.2 generates, whichever version is in use.
/// </summary>
public class DeferredTrackingTests
{
    [Fact]
    public void StartTracking_never_returns_null_while_deferring()
    {
        using var db = new ItemContext();
        var queryContext = CreateQueryContext(db);
        var item = new Item { Id = 1 };

        queryContext.BeginDeferral();
        queryContext.TryGetEntry(ItemType(db).FindPrimaryKey()!, [1], true, out _);

        Assert.Throws<InvalidOperationException>(
            () => queryContext.StartTracking(ItemType(db), item, MongoQueryContext.EmptyShadowValues));
    }

    [Fact]
    public void StartTracking_never_returns_null_while_untracked()
    {
        using var db = new ItemContext();
        var queryContext = CreateQueryContext(db);

        queryContext.BeginUntracked();

        Assert.Throws<InvalidOperationException>(
            () => queryContext.StartTracking(ItemType(db), new Item { Id = 1 }, MongoQueryContext.EmptyShadowValues));
    }

    [Fact]
    public void Materializer_that_reads_the_entry_keeps_its_instance_while_deferring_and_tracks_on_replay()
    {
        using var db = new ItemContext();
        var queryContext = CreateQueryContext(db);
        var item = new Item { Id = 1 };

        queryContext.BeginDeferral();
        var (instance, entry) = Materialize(db, queryContext, item);
        var deferred = Assert.IsType<MongoSimpleTracking>(queryContext.EndDeferral(instance));

        Assert.Same(item, instance);
        Assert.Null(entry); // The include fix-ups take a null entry to mean the row is not tracked yet.
        Assert.Empty(db.ChangeTracker.Entries());

        Assert.Same(item, deferred.Replay(queryContext, item));
        Assert.Same(item, Assert.Single(db.ChangeTracker.Entries()).Entity);
    }

    [Fact]
    public void Materializer_that_reads_the_entry_keeps_its_instance_and_tracks_nothing_while_untracked()
    {
        using var db = new ItemContext();
        var queryContext = CreateQueryContext(db);
        var item = new Item { Id = 1 };

        queryContext.BeginUntracked();
        var (instance, entry) = Materialize(db, queryContext, item);
        queryContext.EndUntracked();

        Assert.Same(item, instance);
        Assert.Null(entry);
        Assert.Empty(db.ChangeTracker.Entries());
    }

    [Fact]
    public void Materializer_that_reads_the_entry_tracks_at_once_when_not_deferring()
    {
        using var db = new ItemContext();
        var queryContext = CreateQueryContext(db);
        var item = new Item { Id = 1 };

        var (instance, entry) = Materialize(db, queryContext, item);

        Assert.Same(item, instance);
        Assert.Same(item, entry!.Entity);
        Assert.Same(item, Assert.Single(db.ChangeTracker.Entries()).Entity);
    }

    [Fact]
    public void Materializer_takes_the_entity_of_the_entry_when_it_is_not_the_instance_it_constructed()
    {
        using var db = new ItemContext();
        var tracked = new Item { Id = 1 };
        db.Attach(tracked);
        var queryContext = CreateQueryContext(db);

        var instance = Expression.Variable(typeof(Item), "instance");
        var entry = Expression.Parameter(typeof(InternalEntityEntry), "entry");
        var body = Expression.Block([instance], Expression.Assign(instance, Expression.New(typeof(Item))), ReadEntity(instance, entry), instance);
        var read = Expression.Lambda<Func<InternalEntityEntry?, Item>>(new DeferrableTrackingExpressionVisitor().Visit(body), entry).Compile();

        Assert.Same(tracked, read(queryContext.TryGetEntry(ItemType(db).FindPrimaryKey()!, [1], true, out _)));
    }

    // entry = queryContext.TryGetEntry(...); entry = { entry = queryContext.StartTracking(...); instance = (Item)entry.Entity; entry }
    private static (object Instance, InternalEntityEntry? Entry) Materialize(ItemContext db, MongoQueryContext queryContext, Item item)
    {
        var entityType = ItemType(db);
        queryContext.TryGetEntry(entityType.FindPrimaryKey()!, [item.Id], true, out _);

        var queryContextParameter = QueryCompilationContext.QueryContextParameter;
        var constructed = Expression.Parameter(typeof(Item), "constructed");
        var instance = Expression.Variable(typeof(Item), "instance");
        var entry = Expression.Variable(typeof(InternalEntityEntry), "entry");
        var startTracking = typeof(QueryContext).GetMethod(nameof(QueryContext.StartTracking))!;
        var snapshotType = startTracking.GetParameters()[2].ParameterType;

        var body = Expression.Block(
            [instance, entry],
            Expression.Assign(instance, constructed),
            Expression.Assign(
                entry,
                Expression.Block(
                    Expression.Assign(
                        entry,
                        Expression.Call(
                            queryContextParameter,
                            startTracking,
                            Expression.Constant(entityType, typeof(IEntityType)),
                            instance,
                            Expression.Constant(
                                MongoQueryContext.EmptyShadowValues,
                                snapshotType.IsByRef ? snapshotType.GetElementType()! : snapshotType))),
                    ReadEntity(instance, entry),
                    entry)),
            Expression.New(
                typeof(ValueTuple<object, InternalEntityEntry?>).GetConstructor([typeof(object), typeof(InternalEntityEntry)])!,
                instance,
                entry));

        return Expression.Lambda<Func<QueryContext, Item, ValueTuple<object, InternalEntityEntry?>>>(
            new DeferrableTrackingExpressionVisitor().Visit(body), queryContextParameter, constructed).Compile()(queryContext, item);
    }

    private static BinaryExpression ReadEntity(ParameterExpression instance, ParameterExpression entry)
        => Expression.Assign(
            instance, Expression.Convert(Expression.Property(entry, nameof(InternalEntityEntry.Entity)), instance.Type));

    private static MongoQueryContext CreateQueryContext(ItemContext db)
    {
        var queryContext = (MongoQueryContext)db.GetService<IQueryContextFactory>().Create();
        queryContext.InitializeStateManager();
        return queryContext;
    }

    private static IEntityType ItemType(ItemContext db)
        => db.Model.FindEntityType(typeof(Item))!;

    private class Item
    {
        public int Id { get; set; }
    }

    private class ItemContext : DbContext
    {
        public DbSet<Item> Items { get; set; }

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
            => optionsBuilder
                .UseMongoDB("mongodb://localhost:27017", "UnitTests")
                .EnableServiceProviderCaching(false)
                .ConfigureWarnings(x => x.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning));
    }
}
