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

#if !EF8

using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations.Schema;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.EntityFrameworkCore.Diagnostics;
using MongoDB.EntityFrameworkCore.Storage;
using Xunit;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Query;

public class ExecuteUpdateTests(TemporaryDatabaseFixture database)
    : IClassFixture<TemporaryDatabaseFixture>
{
    private class Order
    {
        public ObjectId _id { get; set; }
        public string Status { get; set; } = null!; // mapped to "state" via HasElementName
        public int Quantity { get; set; }
        [NotMapped] public string Unmapped { get; set; } = null!;
    }

    private class OrderWithConverter
    {
        public ObjectId _id { get; set; }
        public int Quantity { get; set; } // stored as string via HasConversion
    }

    private class VersionedOrder
    {
        public ObjectId _id { get; set; }
        public string Status { get; set; } = null!;
        public byte[] Version { get; set; } = null!;
    }

    private static void ConfigureVersionedModel(ModelBuilder mb)
        => mb.Entity<VersionedOrder>().Property(e => e.Version).IsRowVersion();

    private abstract class Animal
    {
        public ObjectId _id { get; set; }
        public string Kind { get; set; } = null!;
        public string Name { get; set; } = null!;
    }

    private class Cat : Animal;

    private class Dog : Animal;

    private static void ConfigureHierarchyModel(ModelBuilder mb)
        => mb.Entity<Animal>()
            .HasDiscriminator(a => a.Kind)
            .HasValue<Cat>("cat")
            .HasValue<Dog>("dog");

    // Same self-referencing-within-one-collection shape as StaffMember/DirectReports/ManagerId in
    // CrossCollectionIncludeTests.cs, reused here (as its own model, since that one is a private nested type)
    // to prove a setter value can reach a body with two distinct Employee-typed parameters: the setter's own
    // (`e`) and the nested Max lambda's (`r`).
    private class Employee
    {
        public ObjectId _id { get; set; }
        public int Rank { get; set; }
        public ObjectId? ManagerId { get; set; }
        public Employee Manager { get; set; } = null!;
        public List<Employee> DirectReports { get; set; } = null!;
    }

    private static void ConfigureSelfReferencingNavigationModel(ModelBuilder mb)
        => mb.Entity<Employee>()
            .HasOne(e => e.Manager)
            .WithMany(e => e.DirectReports)
            .HasForeignKey(e => e.ManagerId);

    private static readonly Action<ModelBuilder> ConfigureConverterModel = mb =>
    {
        mb.Entity<OrderWithConverter>().Property(e => e.Quantity).HasConversion<string>();
    };

    private static readonly Action<ModelBuilder> ConfigureModel = mb =>
    {
        mb.Entity<Order>().Property(e => e.Status).HasElementName("state");
    };

    // Representation-sensitive shapes (enum / Guid / DateTime) plus an owned nested property, used to cover the
    // remaining constant-setter shapes SerializeConstant's XML comment claims to handle.
    private enum Priority
    {
        Low,
        High
    }

    private class RichOrder
    {
        public ObjectId _id { get; set; }
        public string? Status { get; set; }
        public Priority Priority { get; set; }
        public Guid Correlation { get; set; }
        public DateTime OccurredAt { get; set; }
        public int Quantity { get; set; }
        public Address Shipping { get; set; } = null!;
    }

    private class Address
    {
        public string City { get; set; } = null!;
    }

    private static void ConfigureRichModel(ModelBuilder mb)
    {
        mb.Entity<RichOrder>().OwnsOne(o => o.Shipping);
        // Owned navigations are auto-included by EF Core convention; on EF9 that auto-include survives into the
        // ExecuteUpdate source query as a Select(Include(...)) wrapper that ClassifyBulkSource does not recognize
        // as a scoping operator (it throws "The 'Select' operator is not supported in a bulk delete or update").
        // Disabling auto-include here keeps that EF-Core-level detail out of these setter-shape tests, which are
        // not about owned-navigation loading.
        mb.Entity<RichOrder>().Navigation(o => o.Shipping).AutoInclude(false);
    }

    private SingleEntityDbContext<Order> CreateSeededContext(
        bool? async = null, [CallerMemberName] string? collectionName = null)
    {
        // `async` is an extra discriminator, not a behavioral flag on this helper: [CallerMemberName] resolves to
        // the enclosing *method*, which is identical for both cases of a [Theory][InlineData(false)][InlineData(true)]
        // conversion. Without threading it through to CreateCollection's name, the sync and async cases would
        // silently share one collection -- and CreateCollection does not fail or drop-and-recreate on a name
        // collision, it just hands back the existing collection (verified empirically), so the collision would be
        // invisible rather than a loud failure. See ExecuteDeleteTests.CreateSeededContext for the same fix.
        var collection = async is null
            ? database.CreateCollection<Order>(collectionName)
            : database.CreateCollection<Order>(collectionName, async);

        using (var seedDb = SingleEntityDbContext.Create(collection, ConfigureModel))
        {
            seedDb.AddRange(
                new Order { _id = ObjectId.GenerateNewId(), Status = "open", Quantity = 10 },
                new Order { _id = ObjectId.GenerateNewId(), Status = "open", Quantity = 20 },
                new Order { _id = ObjectId.GenerateNewId(), Status = "closed", Quantity = 30 });
            seedDb.SaveChanges();
        }

        return SingleEntityDbContext.Create(collection, ConfigureModel);
    }

    [Fact]
    public void ExecuteUpdate_constant_set_updates_matching_and_returns_count()
    {
        using var db = CreateSeededContext();

        var updated = db.Entities
            .Where(o => o.Status == "open")
            .ExecuteUpdate(s => s.SetProperty(o => o.Status, "shipped"));

        Assert.Equal(2, updated);
        Assert.Equal(2, db.Entities.Count(o => o.Status == "shipped"));
        Assert.Equal(1, db.Entities.Count(o => o.Status == "closed"));
    }

    [Fact]
    public void ExecuteUpdate_returns_matched_count_even_when_values_already_match()
    {
        using var db = CreateSeededContext();

        // Both matched docs already have Status "open", so the server reports ModifiedCount 0;
        // ExecuteUpdate must still return the matched-row count (2), matching EF Core's contract
        // (relational providers count a row even when SET writes its existing value).
        var updated = db.Entities
            .Where(o => o.Status == "open")
            .ExecuteUpdate(s => s.SetProperty(o => o.Status, "open"));

        Assert.Equal(2, updated);
    }

    [Fact]
    public void ExecuteUpdate_with_ef_property_setter_updates_matching()
    {
        using var db = CreateSeededContext();

        // The setter target is EF.Property<string>(o, "Status") rather than a direct member access.
        var updated = db.Entities
            .Where(o => o.Status == "open")
            .ExecuteUpdate(s => s.SetProperty(o => EF.Property<string>(o, nameof(Order.Status)), "shipped"));

        Assert.Equal(2, updated);
        Assert.Equal(2, db.Entities.Count(o => o.Status == "shipped"));
    }

    [Fact]
    public void ExecuteUpdate_with_captured_variable_set_value()
    {
        using var db = CreateSeededContext();

        var newStatus = "processing";
        var updated = db.Entities
            .Where(o => o.Quantity >= 20)
            .ExecuteUpdate(s => s.SetProperty(o => o.Status, newStatus));

        Assert.Equal(2, updated);
        Assert.Equal(2, db.Entities.Count(o => o.Status == "processing"));
    }

    [Fact]
    public void ExecuteUpdate_re_evaluates_a_non_parameterizable_setter_value_on_every_execution()
    {
        using var db = CreateSeededContext();

        // Pins the compiled-delegate cache in MongoShapedQueryCompilingExpressionVisitor.EvaluateToConstant, which
        // is keyed on a Setter instance that EF's query cache hands back unchanged on every execution.
        //
        // Reaching that fallback at all takes a deliberately chosen shape. Ordinary setter values never get there:
        // instrumenting EvaluateToConstant across the whole bulk suite (ExecuteUpdateTests, BulkOperations*,
        // NorthwindBulkUpdatesMongoTest) showed every value arriving as an already-extracted query parameter or a
        // ConstantExpression. DateTime.UtcNow is on EF's non-evaluatable list (EvaluatableExpressionFilter), and
        // inside a *value lambda* EF10 leaves it in the tree instead of parameterizing it, so the setter value
        // reaches the provider as a live expression. (Guid.NewGuid() and Random behave the same way but are refused
        // in a setter value lambda -- see ExecuteUpdate_non_deterministic_setter_value_is_refused.)
        // (The value lambda ignores its parameter, so this stays a non-self-referencing setter and is evaluated
        // once per execution rather than per document; that pre-existing semantic is not what this test is about,
        // which is why it targets exactly one document.)
        //
        // Both calls below go through the same local function, so the two expression trees are identical, EF's
        // query cache serves the same compiled query, and the same Setter cache slot is hit twice. Because the
        // cache holds the compiled *delegate* rather than the evaluated *value*, the second execution must
        // re-read the clock and write a different value.
        Assert.Equal(1, RunUpdate());
        var first = ReadStatus();
        Assert.Equal(1, RunUpdate());
        var second = ReadStatus();

        Assert.True(DateTime.TryParse(first, out _), $"expected a timestamp, got '{first}'");
        Assert.True(DateTime.TryParse(second, out _), $"expected a timestamp, got '{second}'");
        Assert.NotEqual(first, second);

        int RunUpdate()
            => db.Entities
                .Where(o => o.Quantity == 10)
                .ExecuteUpdate(s => s.SetProperty(o => o.Status, o => DateTime.UtcNow.ToString("O")));

        // AsNoTracking so the second read is not answered from the change tracker with the first read's value.
        string ReadStatus()
            => db.Entities.AsNoTracking().Single(o => o.Quantity == 10).Status;
    }

    [Fact]
    public void ExecuteUpdate_self_referencing_increments_matched_docs()
    {
        using var db = CreateSeededContext();

        var updated = db.Entities
            .Where(o => o.Status == "open")
            .ExecuteUpdate(s => s.SetProperty(o => o.Quantity, o => o.Quantity + 1));

        Assert.Equal(2, updated);
        var quantities = db.Entities.OrderBy(o => o.Quantity).Select(o => o.Quantity).ToList();
        // open: 10 -> 11, 20 -> 21; closed unchanged: 30
        Assert.Equal(new[] { 11, 21, 30 }, quantities);
    }

    [Fact]
    public async Task ExecuteUpdateAsync_self_referencing_increments_matched_docs()
    {
        using var db = CreateSeededContext();

        var updated = await db.Entities
            .Where(o => o.Quantity >= 20)
            .ExecuteUpdateAsync(s => s.SetProperty(o => o.Quantity, o => o.Quantity * 2));

        Assert.Equal(2, updated);
        var quantities = db.Entities.OrderBy(o => o.Quantity).Select(o => o.Quantity).ToList();
        // 10 unchanged; 20 -> 40; 30 -> 60
        Assert.Equal(new[] { 10, 40, 60 }, quantities);
    }

    [Fact]
    public void ExecuteUpdate_mixed_constant_and_self_referencing_in_one_call()
    {
        using var db = CreateSeededContext();

        var updated = db.Entities
            .Where(o => o.Status == "open")
            .ExecuteUpdate(s => s
                .SetProperty(o => o.Status, "bumped")
                .SetProperty(o => o.Quantity, o => o.Quantity + 5));

        Assert.Equal(2, updated);
        var bumped = db.Entities.Where(o => o.Status == "bumped").OrderBy(o => o.Quantity).Select(o => o.Quantity).ToList();
        Assert.Equal(new[] { 15, 25 }, bumped);
        Assert.Equal(1, db.Entities.Count(o => o.Status == "closed"));
    }

    [Fact]
    public void ExecuteUpdate_without_predicate_updates_everything()
    {
        using var db = CreateSeededContext();

        var updated = db.Entities.ExecuteUpdate(s => s.SetProperty(o => o.Status, "all"));

        Assert.Equal(3, updated);
        Assert.Equal(3, db.Entities.Count(o => o.Status == "all"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteUpdate_with_OrderBy_Take_updates_only_targeted_rows(bool async)
    {
        using var db = CreateSeededContext(async: async);

        // Two-phase: phase 1 reads the top-2 _ids (ordered by Quantity), phase 2 applies the update.
        var updated = async
            ? await db.Entities.OrderBy(o => o.Quantity).Take(2)
                .ExecuteUpdateAsync(s => s.SetProperty(o => o.Status, "archived"))
            : db.Entities.OrderBy(o => o.Quantity).Take(2)
                .ExecuteUpdate(s => s.SetProperty(o => o.Status, "archived"));

        Assert.Equal(2, updated);
        Assert.Equal(2, db.Entities.Count(o => o.Status == "archived"));
        // The highest-quantity row must be untouched.
        Assert.Equal(1, db.Entities.Count(o => o.Status == "closed"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteUpdate_two_phase_self_referencing_setter(bool async)
    {
        using var db = CreateSeededContext(async: async);

        // Two-phase: targets the single lowest-quantity document and increments its Quantity by 5.
        var updated = async
            ? await db.Entities.OrderBy(o => o.Quantity).Take(1)
                .ExecuteUpdateAsync(s => s.SetProperty(o => o.Quantity, o => o.Quantity + 5))
            : db.Entities.OrderBy(o => o.Quantity).Take(1)
                .ExecuteUpdate(s => s.SetProperty(o => o.Quantity, o => o.Quantity + 5));

        Assert.Equal(1, updated);
        // Lowest seeded Quantity is 10; +5 = 15.
        Assert.Contains(db.Entities.ToList(), o => o.Quantity == 15);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteUpdate_two_phase_rolls_back_inside_user_transaction(bool async)
    {
        using var db = CreateSeededContext(async: async);

        // Genuinely exercise the async transaction API on the async case (BeginTransactionAsync/RollbackAsync),
        // not just the async update call -- see ExecuteDeleteTests' rollback/commit twins for the same reasoning.
        if (async)
        {
            using var tx = await db.Database.BeginTransactionAsync();
            await db.Entities.OrderBy(o => o.Quantity).Take(2)
                .ExecuteUpdateAsync(s => s.SetProperty(o => o.Status, "archived"));
            await tx.RollbackAsync();
        }
        else
        {
            using var tx = db.Database.BeginTransaction();
            db.Entities.OrderBy(o => o.Quantity).Take(2)
                .ExecuteUpdate(s => s.SetProperty(o => o.Status, "archived"));
            tx.Rollback();
        }

        Assert.Equal(0, db.Entities.Count(o => o.Status == "archived"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteUpdate_two_phase_with_an_invalid_setter_fails_before_starting_a_transaction(bool async)
    {
        // The brief's suggested shape -- SetProperty(o => o._id, ...) -- does NOT discriminate: a primary-key
        // setter target is rejected by MongoQueryableMethodTranslatingExpressionVisitor.BuildSetter during LINQ
        // translation, which runs while the ExecuteUpdate call itself is being translated, long before this
        // method's MongoBulkPlan is even built. That check would reject the query the same way regardless of
        // this task's transaction/translation reordering, so it passes trivially both before and after the fix.
        //
        // The self-referencing setter with more than one Employee-typed parameter (see
        // ExecuteUpdate_self_referencing_setter_with_nested_entity_typed_parameter_throws below) is different:
        // RebindSetterValueParameters's "more than one" guard runs inside BuildUpdate, which is only invoked at
        // plan-execution time -- lazily, inside RunInBulkTransaction's body, before this fix. Combined with
        // AutoTransactionBehavior.Never and a two-phase source (OrderBy+Take), the two orderings disagree:
        // before the fix, RunInBulkTransaction's AutoTransactionBehavior.Never check throws (mentioning
        // "AutoTransactionBehavior") before body() -- and therefore BuildUpdate -- ever runs; after the fix,
        // BuildUpdate is hoisted ahead of RunInBulkTransaction, so the setter error surfaces first. This shape
        // is used here instead so the test actually discriminates. ExecuteTwoPhaseUpdate and ExecuteTwoPhaseUpdateAsync
        // each hoist BuildUpdate separately, so both are covered.
        var collection = database.CreateCollection<Employee>(
            nameof(ExecuteUpdate_two_phase_with_an_invalid_setter_fails_before_starting_a_transaction), async);
        using var db = SingleEntityDbContext.Create(collection, ConfigureSelfReferencingNavigationModel);
        db.Database.AutoTransactionBehavior = AutoTransactionBehavior.Never;

        var manager = new Employee { _id = ObjectId.GenerateNewId(), Rank = 1 };
        db.Entities.Add(manager);
        db.SaveChanges();

        // AutoTransactionBehavior.Never makes transaction startup impossible, so if the setter is validated
        // first the message must be about the setter, not about transactions.
        var ex = async
            ? await Assert.ThrowsAsync<InvalidOperationException>(
                () => db.Entities.OrderBy(e => e.Rank).Take(1)
                    .ExecuteUpdateAsync(s => s.SetProperty(e => e.Rank, e => e.DirectReports.Max(r => r.Rank))))
            : Assert.Throws<InvalidOperationException>(
                () => db.Entities.OrderBy(e => e.Rank).Take(1)
                    .ExecuteUpdate(s => s.SetProperty(e => e.Rank, e => e.DirectReports.Max(r => r.Rank))));

        Assert.Contains("more than one", ex.Message);
        Assert.DoesNotContain("AutoTransactionBehavior", ex.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteUpdate_two_phase_wraps_a_translation_failure_thrown_during_phase_1_materialization(bool async)
    {
        using var db = CreateSeededContext(async: async);

        // Reproducer for MongoBulkPlan.WrapTargetIdTranslationFailure. A GroupBy subquery inside a Where
        // predicate is not rejected by ClassifyBulkSource (which only inspects the top-level Where/OrderBy/
        // .../Take chain, not what's inside a Where predicate's body) and is not rejected when
        // BuildTargetIdQuery builds the IQueryable either -- verified empirically (against the pre-fix code,
        // with a temporary probe that printed the caught exception's type/stack trace, not committed) that the
        // driver's LINQ provider only rejects this shape once phase 1 is enumerated, throwing
        // MongoDB.Driver.Linq.ExpressionNotSupportedException from inside MaterializeIds's/MaterializeIdsAsync's
        // enumeration -- not from BuildIdDocumentQuery's build call. OrderBy+Take forces the TwoPhase strategy
        // so this exercises that path rather than the single-command one (whose BuildFilter is wrapped
        // differently and was already covered before this task).
        var query = db.Entities
            .Where(o => o.Quantity > db.Entities.GroupBy(x => x.Status).Where(g => g.Count() > 100)
                .Select(g => g.Key.Length).FirstOrDefault())
            .OrderBy(o => o.Quantity).Take(1);

        var ex = async
            ? await Assert.ThrowsAsync<InvalidOperationException>(
                () => query.ExecuteUpdateAsync(s => s.SetProperty(o => o.Status, "x")))
            : Assert.Throws<InvalidOperationException>(
                () => query.ExecuteUpdate(s => s.SetProperty(o => o.Status, "x")));

        Assert.Contains("could not be translated", ex.Message);
    }

    [Fact]
    public async Task ExecuteUpdateAsync_two_phase_propagates_cancellation_unchanged_during_phase_1_materialization()
    {
        // Companion to the reproducer above: MaterializeIdsAsync's catch is narrowed to
        // ExpressionNotSupportedException specifically so that a cancelled ExecuteUpdateAsync still reports a
        // real cancellation exception, not "could not be translated". An already-cancelled token makes this
        // deterministic rather than racing a real query.
        using var db = CreateSeededContext();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        // OperationCanceledException covers both itself and its TaskCanceledException subclass, whichever
        // layer (EF Core's own pre-flight check vs. the driver's cancellationToken plumbing) observes the
        // cancellation first.
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => db.Entities.OrderBy(o => o.Quantity).Take(1)
                .ExecuteUpdateAsync(s => s.SetProperty(o => o.Status, "x"), cts.Token));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteUpdate_two_phase_with_AutoTransactionBehavior_Never_throws_and_changes_nothing(bool async)
    {
        using var db = CreateSeededContext(async: async);
        db.Database.AutoTransactionBehavior = AutoTransactionBehavior.Never;

        // The exception is thrown before the first await -- RunInBulkTransaction's AutoTransactionBehavior.Never
        // guard runs synchronously at the top of both ExecuteUpdate and ExecuteUpdateAsync, before phase 1 ever
        // starts. A method that throws synchronously from an async signature is exactly the kind of thing that
        // breaks silently (turns into a genuinely-async, differently-timed failure) when someone later adds an
        // await earlier in the call path -- pinning ThrowsAsync here keeps that regression visible.
        var ex = async
            ? await Assert.ThrowsAsync<InvalidOperationException>(
                () => db.Entities.OrderBy(o => o.Quantity).Take(2)
                    .ExecuteUpdateAsync(s => s.SetProperty(o => o.Status, "archived")))
            : Assert.Throws<InvalidOperationException>(
                () => db.Entities.OrderBy(o => o.Quantity).Take(2)
                    .ExecuteUpdate(s => s.SetProperty(o => o.Status, "archived")));

        Assert.Contains("AutoTransactionBehavior", AllMessages(ex));
        Assert.Equal(0, db.Entities.Count(o => o.Status == "archived")); // nothing updated
    }

#if EF9
    // EF10 changed the setter parameter to an Action and validates "at least one SetProperty" upstream,
    // so the empty-setter guard only applies to the EF9 translation path (where the raw lambda reaches us).
    [Fact]
    public void ExecuteUpdate_with_no_set_property_throws()
    {
        using var db = CreateSeededContext();

        // A setter lambda with no SetProperty call must be rejected, not run as a no-op updateMany.
        var ex = Assert.Throws<InvalidOperationException>(
            () => db.Entities.ExecuteUpdate(s => s));
        Assert.Contains("SetProperty", AllMessages(ex));
    }
#endif

    // #70: a non-deterministic call in a setter value LAMBDA reads as a per-document value but would be evaluated once per execution
    // and written to every matched document.
    [Fact]
    public void ExecuteUpdate_non_deterministic_setter_value_is_refused()
    {
        using var db = CreateSeededContext();

        string Refused(Action update)
        {
            var ex = Assert.Throws<InvalidOperationException>(update);
            Assert.Contains("once per execution, not once per document", AllMessages(ex));
            return AllMessages(ex);
        }

        Assert.Contains("Guid.NewGuid", Refused(() =>
            db.Entities.ExecuteUpdate(s => s.SetProperty(o => o.Status, o => Guid.NewGuid().ToString()))));
        Assert.Contains("Guid.NewGuid", Refused(() =>
            db.Entities.ExecuteUpdate(s => s.SetProperty(o => o.Status, o => o.Status + Guid.NewGuid()))));

        // Also when the value reads the row (self-referencing path), and for each Random.Next overload.
        Assert.Contains("Random.Next", Refused(() =>
            db.Entities.ExecuteUpdate(s => s.SetProperty(o => o.Quantity, o => o.Quantity + Random.Shared.Next()))));
        Assert.Contains("Random.Next", Refused(() =>
            db.Entities.ExecuteUpdate(s => s.SetProperty(o => o.Quantity, o => Random.Shared.Next(10)))));
        Assert.Contains("Random.Next", Refused(() =>
            db.Entities.ExecuteUpdate(s => s.SetProperty(o => o.Quantity, o => Random.Shared.Next(1, 10)))));
        Assert.Contains("DbFunctionsExtensions.Random", Refused(() =>
            db.Entities.ExecuteUpdate(s => s.SetProperty(o => o.Quantity, o => (int)(EF.Functions.Random() * 10)))));

        // A refused setter anywhere in the list refuses the whole update.
        Refused(() => db.Entities.ExecuteUpdate(s => s
            .SetProperty(o => o.Quantity, 1)
            .SetProperty(o => o.Status, o => Guid.NewGuid().ToString())));

        // Nothing was written.
        Assert.Equal(0, db.Entities.Count(o => o.Status != "open" && o.Status != "closed"));
        Assert.Equal(0, db.Entities.Count(o => o.Quantity == 1));
    }

    [Fact]
    public async Task ExecuteUpdateAsync_non_deterministic_setter_value_is_refused()
    {
        using var db = CreateSeededContext();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => db.Entities.ExecuteUpdateAsync(s => s.SetProperty(o => o.Status, o => Guid.NewGuid().ToString())));

        Assert.Contains("Guid.NewGuid", AllMessages(ex));
        Assert.Equal(0, db.Entities.Count(o => o.Status != "open" && o.Status != "closed"));
    }

    // A value written as a plain argument (not a lambda) reads as one value for every document, and on EF10+ is evaluated by the C#
    // compiler before the provider sees it, so a call there is the same as a variable computed first. Accepted on every EF version.
    [Fact]
    public void ExecuteUpdate_setter_value_that_is_not_a_lambda_is_accepted()
    {
        using var db = CreateSeededContext();

        var status = Guid.NewGuid().ToString();
        Assert.Equal(3, db.Entities.ExecuteUpdate(s => s.SetProperty(o => o.Status, status)));
        Assert.Equal(3, db.Entities.Count(o => o.Status == status));

        Assert.Equal(3, db.Entities.ExecuteUpdate(s => s.SetProperty(o => o.Status, Guid.NewGuid().ToString())));
        Assert.Equal(1, db.Entities.Select(o => o.Status).Distinct().Count());
    }

    [Fact]
    public void ExecuteUpdate_targeting_unmapped_property_throws()
    {
        using var db = CreateSeededContext();

        var ex = Assert.Throws<InvalidOperationException>(
            () => db.Entities.ExecuteUpdate(s => s.SetProperty(o => o.Unmapped, "x")));
        Assert.Contains("Only mapped root scalar properties can be updated", AllMessages(ex));
    }

    private static int Foo(int quantity) => quantity + 1;

    [Fact]
    public void ExecuteUpdate_unsupported_setter_method_reports_the_expression_not_a_reflection_wrapper()
    {
        using var db = CreateSeededContext();

        var ex = Assert.Throws<InvalidOperationException>(
            () => db.Entities.ExecuteUpdate(s => s.SetProperty(o => o.Quantity, o => Foo(o.Quantity))));

        Assert.DoesNotContain("target of an invocation", ex.Message);
        Assert.Contains("Foo", AllMessages(ex));
        Assert.Equal(3, db.Entities.Count(o => o.Quantity > 0)); // nothing updated
    }

    [Fact]
    public void ExecuteUpdate_unsupported_setter_GetHashCode_reports_the_expression_not_a_reflection_wrapper()
    {
        using var db = CreateSeededContext();

        var ex = Assert.Throws<InvalidOperationException>(
            () => db.Entities.ExecuteUpdate(s => s.SetProperty(o => o.Quantity, o => o.Status.GetHashCode())));

        Assert.DoesNotContain("target of an invocation", ex.Message);
        Assert.Contains("GetHashCode", AllMessages(ex));
    }

    [Fact]
    public void ExecuteUpdate_targeting_the_primary_key_throws()
    {
        using var db = CreateSeededContext();

        var ex = Assert.Throws<InvalidOperationException>(
            () => db.Entities.ExecuteUpdate(s => s.SetProperty(o => o._id, ObjectId.GenerateNewId())));

        Assert.Contains("primary key", AllMessages(ex));
    }

    [Fact]
    public void ExecuteUpdate_targeting_the_discriminator_throws()
    {
        var collection = database.CreateCollection<Animal>();
        using var db = SingleEntityDbContext.Create(collection, ConfigureHierarchyModel);

        var ex = Assert.Throws<InvalidOperationException>(
            () => db.Entities.ExecuteUpdate(s => s.SetProperty(a => a.Kind, "dog")));

        Assert.Contains("discriminator", AllMessages(ex));
    }

    [Fact]
    public void ExecuteUpdate_targeting_the_discriminator_throws_when_scoped_to_a_derived_type()
    {
        // Roots the query at the derived type Cat via a "Where(a is Cat)" TPH filter (see
        // ExecuteUpdate_with_OrderBy_Take_updates_only_targeted_rows and ClassifyBulkSource's doc comment for
        // "a TPH discriminator filter rides along as a Where") rather than at the hierarchy root Animal, so a
        // regression that only guards the discriminator when the query is unfiltered would slip past the sibling
        // "_targeting_the_discriminator_throws" test above but not this one. An explicit OfType<Cat>() is also
        // admitted by the bulk-source classifier (EF-361 Task 15) and would hit the same discriminator guard, but
        // it takes the two-phase path rather than this test's single-command one — see
        // BulkOperationsInheritanceTests — so it is deliberately not used here.
        var collection = database.CreateCollection<Animal>();
        using var db = SingleEntityDbContext.Create(collection, ConfigureHierarchyModel);

        var ex = Assert.Throws<InvalidOperationException>(
            () => db.Entities.Where(a => a is Cat).ExecuteUpdate(s => s.SetProperty(a => a.Kind, "dog")));

        Assert.Contains("discriminator", AllMessages(ex));
    }

    [Fact]
    public void ExecuteUpdate_can_set_a_concurrency_token()
    {
        // Deliberate: bulk operations bypass the change tracker entirely, so they neither check nor protect
        // concurrency tokens (unlike SaveChanges, which does both). Explicitly setting a concurrency token via
        // a bulk update is therefore a supported use case, not an oversight — e.g. stamping a new row-version
        // value as part of a bulk change is a legitimate thing to want to do. Relational EF permits this too.
        var collection = database.CreateCollection<VersionedOrder>();
        var id = ObjectId.GenerateNewId();
        using (var seedDb = SingleEntityDbContext.Create(collection, ConfigureVersionedModel))
        {
            seedDb.Add(new VersionedOrder { _id = id, Status = "open", Version = [1, 2, 3, 4, 5, 6, 7, 8] });
            seedDb.SaveChanges();
        }

        var newVersion = new byte[] { 9, 8, 7, 6, 5, 4, 3, 2 };
        using var db = SingleEntityDbContext.Create(collection, ConfigureVersionedModel);
        var updated = db.Entities.ExecuteUpdate(s => s.SetProperty(o => o.Version, newVersion));

        Assert.Equal(1, updated);

        // Assert the persisted value directly, not just the affected-row count, so this test would fail if the
        // token were silently dropped from the $set rather than actually written.
        using var verifyDb = SingleEntityDbContext.Create(collection, ConfigureVersionedModel);
        var stored = verifyDb.Entities.Single(o => o._id == id);
        Assert.Equal(newVersion, stored.Version);
    }

    [Fact]
    public void ExecuteUpdate_self_referencing_value_converter_property_throws()
    {
        var collection = database.CreateCollection<OrderWithConverter>();
        using var db = SingleEntityDbContext.Create(collection, ConfigureConverterModel);

        var ex = Assert.Throws<InvalidOperationException>(
            () => db.Entities.ExecuteUpdate(s => s.SetProperty(o => o.Quantity, o => o.Quantity + 1)));
        Assert.Contains("Self-referencing ExecuteUpdate on property", AllMessages(ex));
        Assert.Contains("value converter", AllMessages(ex));
    }

    [Fact]
    public void ExecuteUpdate_self_referencing_setter_with_nested_entity_typed_parameter_throws()
    {
        // Before the RebindSetterValueParameters guard existed (EF-361), this rendered a *silent no-op*
        // instead of throwing: the setter's own parameter (`e`) and the nested Max lambda's parameter (`r`)
        // are both type Employee, so type-based rebinding (which relies on there being exactly one
        // Employee-typed parameter in the value body) collapsed both onto the same shared parameter. The
        // aggregation then had no free variable to range over and degenerated to `e.Rank` -- i.e. it "updated"
        // Rank to its own current value rather than computing the true max of DirectReports -- with no
        // exception anywhere. This test pins the fix: it now throws instead of silently mis-rendering.
        var collection = database.CreateCollection<Employee>();
        using var db = SingleEntityDbContext.Create(collection, ConfigureSelfReferencingNavigationModel);

        var manager = new Employee { _id = ObjectId.GenerateNewId(), Rank = 1 };
        db.Entities.Add(manager);
        db.SaveChanges();
        db.Entities.AddRange(
            new Employee { _id = ObjectId.GenerateNewId(), Rank = 5, ManagerId = manager._id },
            new Employee { _id = ObjectId.GenerateNewId(), Rank = 9, ManagerId = manager._id });
        db.SaveChanges();

        var ex = Assert.Throws<InvalidOperationException>(
            () => db.Entities.Where(e => e._id == manager._id)
                .ExecuteUpdate(s => s.SetProperty(e => e.Rank, e => e.DirectReports.Max(r => r.Rank))));

        Assert.Contains("more than one", ex.Message);
        Assert.Contains(nameof(Employee), ex.Message);
        Assert.Contains(nameof(Employee.Rank), ex.Message);
    }

    [Fact]
    public void ExecuteUpdate_with_the_same_property_set_twice_keeps_the_last_value()
    {
        using var db = CreateSeededContext();

        var updated = db.Entities.ExecuteUpdate(
            s => s.SetProperty(o => o.Status, "first").SetProperty(o => o.Status, "second"));

        Assert.Equal(db.Entities.Count(), updated);
        Assert.All(db.Entities.AsNoTracking().ToList(), o => Assert.Equal("second", o.Status));
    }

    [Fact]
    public void ExecuteUpdate_constant_set_on_value_converter_property_persists_converted_shape()
    {
        var collection = database.CreateCollection<OrderWithConverter>();
        using (var seedDb = SingleEntityDbContext.Create(collection, ConfigureConverterModel))
        {
            seedDb.AddRange(
                new OrderWithConverter { _id = ObjectId.GenerateNewId(), Quantity = 1 },
                new OrderWithConverter { _id = ObjectId.GenerateNewId(), Quantity = 2 });
            seedDb.SaveChanges();
        }

        using var db = SingleEntityDbContext.Create(collection, ConfigureConverterModel);
        var updated = db.Entities.ExecuteUpdate(s => s.SetProperty(o => o.Quantity, 99));
        Assert.Equal(2, updated);

        // The constant must be serialized through the converter-aware property path, so it persists
        // as a BSON string ("99"), not a raw int — matching how SaveChanges writes the property.
        var raw = collection.Database
            .GetCollection<BsonDocument>(collection.CollectionNamespace.CollectionName)
            .Find(FilterDefinition<BsonDocument>.Empty).ToList();
        Assert.Equal(2, raw.Count);
        Assert.All(raw, d => Assert.Equal(BsonType.String, d["Quantity"].BsonType));
        Assert.All(raw, d => Assert.Equal("99", d["Quantity"].AsString));

        // And it round-trips back through EF as the original CLR int.
        Assert.All(db.Entities.ToList(), o => Assert.Equal(99, o.Quantity));
    }

    [Fact]
    public void ExecuteUpdate_setting_null_writes_null()
    {
        var collection = database.CreateCollection<RichOrder>(nameof(ExecuteUpdate_setting_null_writes_null));
        using (var seed = SingleEntityDbContext.Create(collection, ConfigureRichModel))
        {
            seed.Add(new RichOrder
            {
                _id = ObjectId.GenerateNewId(), Status = "open", Shipping = new Address { City = "Reading" }
            });
            seed.SaveChanges();
        }

        using var db = SingleEntityDbContext.Create(collection, ConfigureRichModel);

        var updated = db.Entities.ExecuteUpdate(s => s.SetProperty(o => o.Status, (string?)null));

        Assert.Equal(1, updated);
        Assert.Null(db.Entities.Single().Status);
    }

    [Fact]
    public void ExecuteUpdate_setting_enum_Guid_and_DateTime_writes_the_same_BSON_as_SaveChanges()
    {
        // SerializeConstant's XML comment claims constants are serialized "using the same property serializer
        // the write pipeline uses, so enum / Guid / representation handling matches inserts and SaveChanges
        // updates." Reading the bulk-updated value back through EF would only prove the bulk path is
        // self-consistent (a representation mismatch would break the read too, since the read uses the same
        // serializer) -- it would not prove equivalence with SaveChanges. So this test writes the same three
        // values a second way, through SaveChanges, and compares the two documents' *raw* stored BSON
        // field-by-field. That would catch, e.g., a bulk path that wrote a Guid as a string where SaveChanges
        // writes binary, which an EF-mediated read-back would not.
        var collection = database.CreateCollection<RichOrder>(
            nameof(ExecuteUpdate_setting_enum_Guid_and_DateTime_writes_the_same_BSON_as_SaveChanges));
        var correlation = Guid.NewGuid();
        // BSON DateTimes are millisecond-precision; this value has no sub-second component so it round-trips
        // exactly. Assert.Equal on DateTime compares ticks only and ignores Kind -- Kind is asserted explicitly
        // below rather than relied upon implicitly.
        var occurredAt = new DateTime(2026, 7, 30, 12, 0, 0, DateTimeKind.Utc);

        var bulkTargetId = ObjectId.GenerateNewId();
        var saveChangesId = ObjectId.GenerateNewId();

        using (var seed = SingleEntityDbContext.Create(collection, ConfigureRichModel))
        {
            // The bulk-update target: seeded without the representation-sensitive values, so the ExecuteUpdate
            // below is what actually writes them.
            seed.Add(new RichOrder { _id = bulkTargetId, Shipping = new Address { City = "Reading" } });
            // The comparison document: written entirely through SaveChanges with the *same* values, so its raw
            // BSON is the ground truth the bulk path must match.
            seed.Add(new RichOrder
            {
                _id = saveChangesId,
                Priority = Priority.High,
                Correlation = correlation,
                OccurredAt = occurredAt,
                Shipping = new Address { City = "Reading" }
            });
            seed.SaveChanges();
        }

        using (var db = SingleEntityDbContext.Create(collection, ConfigureRichModel))
        {
            var updated = db.Entities.Where(o => o._id == bulkTargetId).ExecuteUpdate(
                s => s.SetProperty(o => o.Priority, Priority.High)
                    .SetProperty(o => o.Correlation, correlation)
                    .SetProperty(o => o.OccurredAt, occurredAt));

            Assert.Equal(1, updated);

            // Self-consistency through EF: a representation mismatch inside the bulk path alone would already
            // break this read, since materialization uses the same property serializer.
            var actual = db.Entities.Single(o => o._id == bulkTargetId);
            Assert.Equal(Priority.High, actual.Priority);
            Assert.Equal(correlation, actual.Correlation);
            Assert.Equal(occurredAt, actual.OccurredAt);
            Assert.Equal(DateTimeKind.Utc, actual.OccurredAt.Kind);
        }

        // The actual claim under test: raw BSON identical to what SaveChanges wrote for the same values.
        var rawCollection = collection.Database.GetCollection<BsonDocument>(collection.CollectionNamespace.CollectionName);
        var bulkDoc = rawCollection.Find(new BsonDocument("_id", bulkTargetId)).Single();
        var saveChangesDoc = rawCollection.Find(new BsonDocument("_id", saveChangesId)).Single();

        foreach (var field in new[] { nameof(RichOrder.Priority), nameof(RichOrder.Correlation), nameof(RichOrder.OccurredAt) })
        {
            Assert.Equal(saveChangesDoc[field].BsonType, bulkDoc[field].BsonType);
            Assert.Equal(saveChangesDoc[field], bulkDoc[field]);
        }
    }

    [Fact]
    public void ExecuteUpdate_targeting_an_owned_nested_property_throws()
    {
        var collection = database.CreateCollection<RichOrder>(
            nameof(ExecuteUpdate_targeting_an_owned_nested_property_throws));
        using var db = SingleEntityDbContext.Create(collection, ConfigureRichModel);

        // Nested/owned setter targets are outside the supported subset; the rejection is part of the contract
        // and is stated in the README ("Setters must target mapped root scalar properties ... nested/owned
        // properties, key properties ... and the type discriminator cannot be set").
        var ex = Assert.Throws<InvalidOperationException>(
            () => db.Entities.ExecuteUpdate(s => s.SetProperty(o => o.Shipping.City, "Bath")));

        Assert.Contains("Only mapped root scalar properties can be updated", AllMessages(ex));
    }

    [Fact]
    public void ExecuteUpdate_self_referencing_on_a_field_absent_from_the_document_writes_null()
    {
        // Pipeline-form $set evaluates $add over a missing field as null, so the property is set to null rather
        // than left alone. This is document-model-specific behaviour that callers need to know about; the test
        // exists to pin it, not to bless it. If the team decides it should instead be rejected or skipped,
        // change the production code and this assertion together.
        var collection = database.CreateCollection<RichOrder>(
            nameof(ExecuteUpdate_self_referencing_on_a_field_absent_from_the_document_writes_null));
        var rawCollection = collection.Database.GetCollection<BsonDocument>(collection.CollectionNamespace.CollectionName);
        var id = ObjectId.GenerateNewId();
        rawCollection.InsertOne(new BsonDocument { { "_id", id }, { "Status", "open" } });

        using var db = SingleEntityDbContext.Create(collection, ConfigureRichModel);

        var updated = db.Entities.ExecuteUpdate(s => s.SetProperty(o => o.Quantity, o => o.Quantity + 1));

        Assert.Equal(1, updated);

        // Read the resulting document back rather than trusting the matched-count alone: that count would be
        // 1 whether $add over the missing field wrote null, left the field untouched, or wrote something else
        // entirely, so it does not by itself confirm what this test's name claims.
        var raw = rawCollection.Find(new BsonDocument("_id", id)).Single();
        Assert.True(raw.Contains("Quantity"), "Expected the Quantity field to be present after the update.");
        Assert.Equal(BsonType.Null, raw["Quantity"].BsonType);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteUpdate_logs_ExecutedBulkUpdate_event_with_count(bool async)
    {
        var (loggerFactory, spyLogger) = SpyLoggerProvider.Create();
        var collection = database.CreateCollection<Order>(nameof(ExecuteUpdate_logs_ExecutedBulkUpdate_event_with_count), async);

        using (var seedDb = SingleEntityDbContext.Create(collection, ConfigureModel))
        {
            seedDb.AddRange(
                new Order { _id = ObjectId.GenerateNewId(), Status = "open", Quantity = 10 },
                new Order { _id = ObjectId.GenerateNewId(), Status = "open", Quantity = 20 },
                new Order { _id = ObjectId.GenerateNewId(), Status = "closed", Quantity = 30 });
            seedDb.SaveChanges();
        }

        using var db = SingleEntityDbContext.Create(collection, loggerFactory, ConfigureModel);

        var updated = async
            ? await db.Entities.Where(o => o.Status == "open")
                .ExecuteUpdateAsync(s => s.SetProperty(o => o.Status, "shipped"))
            : db.Entities.Where(o => o.Status == "open")
                .ExecuteUpdate(s => s.SetProperty(o => o.Status, "shipped"));

        Assert.Equal(2, updated);

        var executingMessage = spyLogger.GetLogMessageByEventId(MongoEventId.ExecutingBulkUpdate);
        Assert.Contains("Executing Bulk Update", executingMessage);
        Assert.Contains($"Collection='{collection.CollectionNamespace}'", executingMessage);

        var executedMessage = spyLogger.GetLogMessageByEventId(MongoEventId.ExecutedBulkUpdate);
        Assert.Contains("Executed Bulk Update", executedMessage);
        Assert.Contains($"Collection='{collection.CollectionNamespace}'", executedMessage);
        Assert.Contains("Matched=2", executedMessage);
        Assert.Contains("Modified=2", executedMessage);
    }

    [Fact]
    public void ExecuteUpdate_event_reports_both_matched_and_modified_counts()
    {
        var (loggerFactory, spyLogger) = SpyLoggerProvider.Create();
        var collection = database.CreateCollection<Order>(
            nameof(ExecuteUpdate_event_reports_both_matched_and_modified_counts));
        collection.InsertMany(
        [
            new Order { _id = ObjectId.GenerateNewId(), Status = "open", Quantity = 1 },
            new Order { _id = ObjectId.GenerateNewId(), Status = "open", Quantity = 1 }
        ]);

        using var db = SingleEntityDbContext.Create(collection, loggerFactory);

        // Both documents match; only the one whose Status differs is actually modified.
        var updated = db.Entities.Where(o => o.Status == "open").ExecuteUpdate(s => s.SetProperty(o => o.Status, "open"));

        Assert.Equal(2, updated);

        var executed = spyLogger.GetLogMessageByEventId(MongoEventId.ExecutedBulkUpdate);
        Assert.Contains("Matched=2", executed);
        Assert.Contains("Modified=0", executed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteUpdate_two_phase_empty_target_returns_zero(bool async)
    {
        using var db = CreateSeededContext(async: async);

        // Two-phase phase 1 finds no targets, so phase 2 is skipped and nothing is written.
        var updated = async
            ? await db.Entities.Where(o => o.Status == "nonexistent").OrderBy(o => o.Quantity).Take(5)
                .ExecuteUpdateAsync(s => s.SetProperty(o => o.Status, "x"))
            : db.Entities.Where(o => o.Status == "nonexistent").OrderBy(o => o.Quantity).Take(5)
                .ExecuteUpdate(s => s.SetProperty(o => o.Status, "x"));

        Assert.Equal(0, updated);
        Assert.Equal(0, db.Entities.Count(o => o.Status == "x"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteUpdate_two_phase_returns_matched_count_even_when_values_already_match(bool async)
    {
        using var db = CreateSeededContext(async: async);

        // Two-phase (OrderBy + Take) targeting the two "open" docs and setting Status to its existing value:
        // the server reports ModifiedCount 0, but ExecuteUpdate must still return the matched-row count (2)
        // through the { _id: { $in: ... } } UpdateMany path, matching EF Core's contract.
        var updated = async
            ? await db.Entities.Where(o => o.Status == "open").OrderBy(o => o.Quantity).Take(2)
                .ExecuteUpdateAsync(s => s.SetProperty(o => o.Status, "open"))
            : db.Entities.Where(o => o.Status == "open").OrderBy(o => o.Quantity).Take(2)
                .ExecuteUpdate(s => s.SetProperty(o => o.Status, "open"));

        Assert.Equal(2, updated);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteUpdate_with_Where_and_Skip_Take_scopes_to_window(bool async)
    {
        using var db = CreateSeededContext(async: async);

        // "open" docs are Quantity 10 and 20; Skip(1).Take(1) over ascending Quantity targets only the 20.
        var updated = async
            ? await db.Entities.Where(o => o.Status == "open").OrderBy(o => o.Quantity).Skip(1).Take(1)
                .ExecuteUpdateAsync(s => s.SetProperty(o => o.Status, "windowed"))
            : db.Entities.Where(o => o.Status == "open").OrderBy(o => o.Quantity).Skip(1).Take(1)
                .ExecuteUpdate(s => s.SetProperty(o => o.Status, "windowed"));

        Assert.Equal(1, updated);
        Assert.Equal(1, db.Entities.Count(o => o.Status == "windowed"));
        Assert.Contains(db.Entities.ToList(), o => o.Status == "windowed" && o.Quantity == 20);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteUpdate_two_phase_logs_ExecutingBulkUpdate_with_target_count(bool async)
    {
        var (loggerFactory, spyLogger) = SpyLoggerProvider.Create();
        using var diagnosticSpy = DiagnosticSourceSpy.Create();
        var collection = database.CreateCollection<Order>(
            nameof(ExecuteUpdate_two_phase_logs_ExecutingBulkUpdate_with_target_count), async);

        using (var seedDb = SingleEntityDbContext.Create(collection, ConfigureModel))
        {
            seedDb.AddRange(
                new Order { _id = ObjectId.GenerateNewId(), Status = "open", Quantity = 10 },
                new Order { _id = ObjectId.GenerateNewId(), Status = "open", Quantity = 20 },
                new Order { _id = ObjectId.GenerateNewId(), Status = "closed", Quantity = 30 });
            seedDb.SaveChanges();
        }

        using var db = SingleEntityDbContext.Create(collection, loggerFactory, ConfigureModel);

        // Two-phase path (OrderBy + Take), exercised both sync and async.
        var updated = async
            ? await db.Entities.OrderBy(o => o.Quantity).Take(2)
                .ExecuteUpdateAsync(s => s.SetProperty(o => o.Status, "archived"))
            : db.Entities.OrderBy(o => o.Quantity).Take(2)
                .ExecuteUpdate(s => s.SetProperty(o => o.Status, "archived"));

        Assert.Equal(2, updated);

        // Each phase is its own round trip with its own pair of events: the read of the target ids, then the write by _id.
        var readingMessage = spyLogger.GetBulkLogMessageByEventId(MongoEventId.ExecutingBulkUpdate, "ReadTargets");
        Assert.Contains("Targets=-", readingMessage);
        var readMessage = spyLogger.GetBulkLogMessageByEventId(MongoEventId.ExecutedBulkUpdate, "ReadTargets");
        Assert.Contains("Targets=2,", readMessage);
        Assert.Contains("Matched=0, Modified=0", readMessage);

        var executingMessage = spyLogger.GetBulkLogMessageByEventId(MongoEventId.ExecutingBulkUpdate, "WriteTargets");
        Assert.Contains("Executing Bulk Update", executingMessage);
        Assert.Contains($"Collection='{collection.CollectionNamespace}'", executingMessage);
        Assert.Contains("Strategy=TwoPhase", executingMessage);
        Assert.Contains("Targets=2,", executingMessage);
        var executedMessage = spyLogger.GetBulkLogMessageByEventId(MongoEventId.ExecutedBulkUpdate, "WriteTargets");
        Assert.Contains("Matched=2", executedMessage);

        // Pin the DiagnosticSource payload too, not just the ILogger message: Strategy must be carried on the
        // event data itself (not re-derived from TargetCount), and the payload's own message generator must
        // render the same "Strategy=TwoPhase" text as the ILogger path above.
        var executingEventData = diagnosticSpy.Payloads.OfType<MongoBulkUpdateEventData>()
            .Single(e => e.TargetCount == 2 && e.ModifyCount == 0 && e.MatchedCount == 0 && e.Command != null);
        Assert.Equal("TwoPhase", executingEventData.Strategy);
        Assert.Equal("WriteTargets", executingEventData.Phase);
        Assert.Contains("Strategy=TwoPhase", executingEventData.ToString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteUpdate_two_phase_auto_transaction_logs_transaction_lifecycle(bool async)
    {
        var (loggerFactory, spyLogger) = SpyLoggerProvider.Create();
        var collection = database.CreateCollection<Order>(
            nameof(ExecuteUpdate_two_phase_auto_transaction_logs_transaction_lifecycle), async);

        using (var seedDb = SingleEntityDbContext.Create(collection, ConfigureModel))
        {
            seedDb.AddRange(
                new Order { _id = ObjectId.GenerateNewId(), Status = "open", Quantity = 10 },
                new Order { _id = ObjectId.GenerateNewId(), Status = "open", Quantity = 20 });
            seedDb.SaveChanges();
        }

        using var db = SingleEntityDbContext.Create(collection, loggerFactory, ConfigureModel);

        // No explicit BeginTransaction: the two-phase path (OrderBy + Take) auto-starts one
        // and must log both its begin and commit lifecycle events.
        var updated = async
            ? await db.Entities.OrderBy(o => o.Quantity).Take(1)
                .ExecuteUpdateAsync(s => s.SetProperty(o => o.Status, "archived"))
            : db.Entities.OrderBy(o => o.Quantity).Take(1)
                .ExecuteUpdate(s => s.SetProperty(o => o.Status, "archived"));

        Assert.Equal(1, updated);

        var startedMessage = spyLogger.GetLogMessageByEventId(MongoEventId.TransactionStarted);
        Assert.Contains("Began transaction", startedMessage);
        var committedMessage = spyLogger.GetLogMessageByEventId(MongoEventId.TransactionCommitted);
        Assert.Contains("Committed transaction", committedMessage);
    }

    // EF11 reports the translation failure details as the inner exception rather than in the message.
    private static string AllMessages(Exception exception)
        => string.Join(" ", exception.InnerException is null
            ? [exception.Message]
            : [exception.Message, AllMessages(exception.InnerException)]);
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteUpdate_two_phase_splits_phase_2_across_batches_inside_one_transaction(bool async)
    {
        // The update twin of
        // ExecuteDeleteTests.ExecuteDelete_two_phase_splits_phase_2_across_batches_inside_one_transaction --
        // see there for why the internal ceiling override is needed and what each assertion falsifies. This is
        // not redundant with the delete test: UpdateByIds/UpdateByIdsAsync accumulate two counters
        // (MatchedCount and ModifiedCount) rather than one, and only this test would catch a loop that
        // mis-handled the second one -- whether by reporting its last batch's value or by accumulating it from
        // the wrong result property.
        //
        // The two counters are therefore seeded to differ: 2 of the 7 documents are already "archived", so they
        // match the $in filter and are written by the $set but are not actually modified. The expected outcome is
        // Matched=7, Modified=5. With every document changing state both totals would be 7, and a cross-assigning
        // bug (`modified += result.MatchedCount`) would pass unnoticed.
        const int seedCount = 7;
        const int alreadyArchivedCount = 2;
        const int expectedModified = seedCount - alreadyArchivedCount; // 5
        const int batchSize = 2;
        const int expectedBatches = 4; // ceil(7 / 2)

        var collectionName =
            $"{nameof(ExecuteUpdate_two_phase_splits_phase_2_across_batches_inside_one_transaction)}{async}";
        var collection = database.CreateCollection<Order>(collectionName);

        // Quantity is the OrderBy key, so it also fixes which batch each document lands in: [0,1] [2,3] [4,5] [6].
        // The two already-"archived" documents are deliberately put in *different* batches, and the final
        // single-document batch is one that genuinely changes -- so a loop reporting the last batch's Modified
        // (1) or Matched (1) cannot coincide with either expected total.
        var alreadyArchivedQuantities = new[] { 0, 3 };

        using (var seedDb = SingleEntityDbContext.Create(collection, ConfigureModel))
        {
            seedDb.AddRange(Enumerable.Range(0, seedCount)
                .Select(i => new Order
                {
                    _id = ObjectId.GenerateNewId(),
                    Status = alreadyArchivedQuantities.Contains(i) ? "archived" : "open",
                    Quantity = i
                }));
            seedDb.SaveChanges();
        }

        var clientSettings = MongoClientSettings.FromConnectionString(database.TestServer.ConnectionString);
        var commandSpy = CommandCaptureSpy.AttachTo(clientSettings);
        using var spyClient = new MongoClient(clientSettings);
        var spyCollection = spyClient
            .GetDatabase(database.MongoDatabase.DatabaseNamespace.DatabaseName)
            .GetCollection<Order>(collectionName);

        var (loggerFactory, spyLogger) = SpyLoggerProvider.Create();
        using var db = SingleEntityDbContext.Create(spyCollection, loggerFactory, ConfigureModel);

        int updated;
        using (MongoBulkOperationExecutor.OverrideMaxIdsPerBulkCommand(batchSize))
        {
            updated = async
                ? await db.Entities.OrderBy(o => o.Quantity).Take(seedCount)
                    .ExecuteUpdateAsync(s => s.SetProperty(o => o.Status, "archived"))
                : db.Entities.OrderBy(o => o.Quantity).Take(seedCount)
                    .ExecuteUpdate(s => s.SetProperty(o => o.Status, "archived"));
        }

        // Snapshot the wire counts before any verification read runs on this same spy client, so the assertions
        // below describe only the bulk operation's own traffic -- see the delete twin for the reasoning.
        var updateCommandCount = commandSpy.CommandNames.Count(name => name == "update");
        var commitCount = commandSpy.CommandNames.Count(name => name == "commitTransaction");

        Assert.Equal(seedCount, updated);
        Assert.Equal(seedCount, db.Entities.Count(o => o.Status == "archived"));

        Assert.Equal(expectedBatches, updateCommandCount);
        Assert.Equal(1, commitCount);

        var executingMessages = spyLogger.GetLogMessagesByEventId(MongoEventId.ExecutingBulkUpdate);
        Assert.Equal(expectedBatches + 1, executingMessages.Count);
        Assert.All(executingMessages, message => Assert.Contains("Strategy=TwoPhase", message));

        // Every round trip (the ReadTargets read, then each phase-2 batch) raises its own Executing event followed by
        // its own Executed event; see MongoBulkOperationExecutor's comment above ReadTargets/UpdateByIds.
        var executedMessages = spyLogger.GetLogMessagesByEventId(MongoEventId.ExecutedBulkUpdate);
        Assert.Equal(expectedBatches + 1, executedMessages.Count);

        // The ReadTargets Executed event reports how many ids the read found.
        Assert.Contains(
            $"Targets={seedCount},", Assert.Single(executedMessages, message => message.Contains("Phase=ReadTargets,")));

        // The WriteTargets Executed events each report their own batch's counts, and both accumulated counters must
        // sum to their own run total, independently: all 7 documents matched the $in filter, but only the 5 that were
        // not already "archived" were genuinely modified.
        var writeExecutedMessages = executedMessages.Where(message => message.Contains("Phase=WriteTargets,")).ToList();
        Assert.Equal(
            seedCount, writeExecutedMessages.Sum(message => CountAfterLabel(message, "Matched=")));
        Assert.Equal(
            expectedModified,
            writeExecutedMessages.Sum(message => CountAfterLabel(message, "Modified=")));

        static long CountAfterLabel(string message, string label)
        {
            var start = message.IndexOf(label) + label.Length;
            var end = message.IndexOf(',', start);
            return long.Parse(end < 0 ? message[start..] : message[start..end], System.Globalization.CultureInfo.InvariantCulture);
        }
    }
}

#endif
