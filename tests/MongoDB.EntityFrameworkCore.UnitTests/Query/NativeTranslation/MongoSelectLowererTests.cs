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
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Conventions.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.EntityFrameworkCore.Extensions;
using MongoDB.EntityFrameworkCore.Metadata;
using MongoDB.EntityFrameworkCore.Query.Expressions;
using MongoDB.EntityFrameworkCore.Query.NativeTranslation;
using MongoDB.EntityFrameworkCore.Query.NativeTranslation.Stages;

namespace MongoDB.EntityFrameworkCore.UnitTests.Query.NativeTranslation;

/// <summary>
/// Tests for <see cref="MongoSelectLowerer"/>, which turns the native-translation slots
/// on <see cref="MongoQueryExpression"/> into a typed <see cref="MongoPipelineStage"/> list
/// in canonical pipeline order ($match → $sort → $skip → $limit → $lookup/$unwind).
/// </summary>
public class MongoSelectLowererTests
{
    private class StubEntity
    {
        public ObjectId Id { get; set; }
        public string Name { get; set; } = "";
        public int A { get; set; }
    }

    private static MongoQueryExpression TestSelect()
    {
        using var db = SingleEntityDbContext.Create<StubEntity>();
        var entityType = db.Model.GetEntityTypes().First();
        return new MongoQueryExpression(entityType);
    }

    // StubEntity with a property mapped onto the first synthetic sort field name ("__sort0"), for the
    // collision guard.
    private static MongoQueryExpression TestSelectWithReservedElementName()
    {
        using var db = SingleEntityDbContext.Create<StubEntity>(
            mb => mb.Entity<StubEntity>().Property(x => x.Name).HasElementName("__sort0"));
        var entityType = db.Model.GetEntityTypes().First();
        return new MongoQueryExpression(entityType);
    }

    private class OwnedThing
    {
        public int Value { get; set; }
    }

    private class StubEntityWithOwned
    {
        public ObjectId Id { get; set; }
        public int A { get; set; }
        public OwnedThing Owned { get; set; } = new();
    }

    // An owned navigation whose containing element name is "__sort0" — pins TopLevelElementNames' embedded-
    // navigation arm.
    private static MongoQueryExpression TestSelectWithReservedEmbeddedElementName()
    {
        using var db = SingleEntityDbContext.Create<StubEntityWithOwned>(
            mb => mb.Entity<StubEntityWithOwned>().OwnsOne(x => x.Owned).HasElementName("__sort0"));
        var entityType = db.Model.FindEntityType(typeof(StubEntityWithOwned))!;
        return new MongoQueryExpression(entityType);
    }

    private class ComplexThing
    {
        public int Value { get; set; }
    }

    private class StubEntityWithComplex
    {
        public ObjectId Id { get; set; }
        public int A { get; set; }
        public ComplexThing Complex { get; set; } = new();
    }

    // A complex property renamed to "__sort0" — pins TopLevelElementNames' complex-property arm
    // (GetProperties() doesn't see a ComplexProperty's top-level slot; cf. IsWholeElementRepresentable).
    private static MongoQueryExpression TestSelectWithReservedComplexElementName()
    {
        // Complex types are blocked by the model validator until supported, so build the model with conventions only.
        using var db = SingleEntityDbContext.Create<StubEntityWithComplex>();
        var conventionSet = ((IInfrastructure<IServiceProvider>)db).Instance
            .GetRequiredService<IConventionSetBuilder>().CreateConventionSet();
        var modelBuilder = new ModelBuilder(conventionSet);
        modelBuilder.Entity<StubEntityWithComplex>().ComplexProperty(x => x.Complex)
            .Metadata.SetAnnotation(MongoAnnotationNames.ElementName, "__sort0");
        var entityType = modelBuilder.FinalizeModel().FindEntityType(typeof(StubEntityWithComplex))!;
        return new MongoQueryExpression(entityType);
    }

    // Resolves a real mapped property into a MongoFieldExpression (a genuine field key, unlike the
    // MongoConstantExpression placeholders some tests use).
    private static MongoFieldExpression FieldRef(MongoQueryExpression query, string name)
    {
        var property = query.CollectionExpression.EntityType.FindProperty(name)!;
        return new MongoFieldExpression(property, property.GetElementName());
    }

    private static MongoBinaryExpression Sum() => new(
        MongoBinaryOperator.Add,
        new MongoElementRefExpression("A", typeof(int)),
        new MongoElementRefExpression("B", typeof(int)));

    private static MongoBinaryExpression Product() => new(
        MongoBinaryOperator.Multiply,
        new MongoElementRefExpression("A", typeof(int)),
        new MongoElementRefExpression("B", typeof(int)));

    private static MongoQueryExpression BuildComputedSortQuery()
    {
        var query = TestSelect();
        query.Select.StartOrReplaceSort(new MongoOrdering(Sum(), Ascending: true));
        return query;
    }

    // A cross-collection reference nav (FK-based HasMany/WithOne), distinct from the owned Items fixture; needed to
    // build a ForceUnwind-collection LookupExpression.

    private class ReferenceChild
    {
        public ObjectId Id { get; set; }
        public ObjectId ParentId { get; set; }
        public decimal Total { get; set; }
    }

    private class ReferenceParent
    {
        public ObjectId Id { get; set; }
        public string Name { get; set; } = "";
        public List<ReferenceChild> Children { get; set; } = [];
    }

    private static (MongoQueryExpression Query, INavigation Navigation) TestReferenceSelect()
    {
        using var db = SingleEntityDbContext.Create<ReferenceParent>(mb =>
        {
            mb.Entity<ReferenceChild>();
            mb.Entity<ReferenceParent>().HasMany(p => p.Children).WithOne().HasForeignKey(c => c.ParentId);
        });
        var entityType = db.Model.FindEntityType(typeof(ReferenceParent))!;
        var navigation = entityType.FindNavigation(nameof(ReferenceParent.Children))!;
        return (new MongoQueryExpression(entityType), navigation);
    }

    [Fact]
    public void Empty_slots_lower_to_no_stages()
    {
        var select = TestSelect();
        var stages = new MongoSelectLowerer().Lower(select);
        Assert.Empty(stages);
    }

    [Fact]
    public void Predicate_ordering_offset_limit_lower_in_canonical_order()
    {
        var select = TestSelect();
        select.Select.AddPredicateConjunct(new MongoConstantExpression(true, null));
        select.Select.StartOrReplaceSort(new MongoOrdering(FieldRef(select, "A"), true));
        select.Select.AppendSkip(new MongoConstantExpression(5, null));
        select.Select.AppendLimit(new MongoConstantExpression(10, null));

        var stages = new MongoSelectLowerer().Lower(select);

        Assert.Equal(4, stages.Count);
        Assert.IsType<MongoMatchStage>(stages[0]);
        Assert.IsType<MongoSortStage>(stages[1]);
        Assert.IsType<MongoSkipStage>(stages[2]);
        Assert.IsType<MongoLimitStage>(stages[3]);
    }

    [Fact]
    public void Only_predicate_lowers_to_single_match_stage()
    {
        var select = TestSelect();
        select.Select.AddPredicateConjunct(new MongoConstantExpression(true, null));

        var stages = new MongoSelectLowerer().Lower(select);

        Assert.Single(stages);
        Assert.IsType<MongoMatchStage>(stages[0]);
    }

    [Fact]
    public void Match_stage_carries_the_predicate_expression()
    {
        var select = TestSelect();
        var predicate = new MongoConstantExpression(42, null);
        select.Select.AddPredicateConjunct(predicate);

        var stages = new MongoSelectLowerer().Lower(select);

        var matchStage = Assert.IsType<MongoMatchStage>(stages[0]);
        Assert.Same(predicate, matchStage.Predicate);
    }

    [Fact]
    public void Only_orderings_lower_to_single_sort_stage()
    {
        var select = TestSelect();
        select.Select.StartOrReplaceSort(new MongoOrdering(FieldRef(select, "A"), true));
        select.Select.AppendThenBy(new MongoOrdering(FieldRef(select, "Name"), false));

        var stages = new MongoSelectLowerer().Lower(select);

        Assert.Single(stages);
        var sortStage = Assert.IsType<MongoSortStage>(stages[0]);
        Assert.Equal(2, sortStage.Orderings.Count);
    }

    [Fact]
    public void Only_offset_lowers_to_single_skip_stage()
    {
        var select = TestSelect();
        var offset = new MongoConstantExpression(10, null);
        select.Select.AppendSkip(offset);

        var stages = new MongoSelectLowerer().Lower(select);

        Assert.Single(stages);
        var skipStage = Assert.IsType<MongoSkipStage>(stages[0]);
        Assert.Same(offset, skipStage.Offset);
    }

    [Fact]
    public void Only_limit_lowers_to_single_limit_stage()
    {
        var select = TestSelect();
        var limit = new MongoConstantExpression(5, null);
        select.Select.AppendLimit(limit);

        var stages = new MongoSelectLowerer().Lower(select);

        Assert.Single(stages);
        var limitStage = Assert.IsType<MongoLimitStage>(stages[0]);
        Assert.Same(limit, limitStage.Limit);
    }

    [Fact]
    public void Sort_stage_carries_orderings_from_the_slot()
    {
        var select = TestSelect();
        var keyExpr = FieldRef(select, "A");
        select.Select.StartOrReplaceSort(new MongoOrdering(keyExpr, Ascending: true));

        var stages = new MongoSelectLowerer().Lower(select);

        var sortStage = Assert.IsType<MongoSortStage>(stages[0]);
        var ordering = Assert.Single(sortStage.Orderings);
        Assert.Same(keyExpr, ordering.KeySelector);
        Assert.True(ordering.Ascending);
    }

    [Fact]
    public void Projection_lowers_to_a_project_stage_last()
    {
        var query = TestSelect();
        query.Select.AddPredicateConjunct(new MongoConstantExpression(true, null));
        query.Select.AddProjection(new MongoProjection("Name", new MongoConstantExpression(0, null)));

        var stages = new MongoSelectLowerer().Lower(query);

        Assert.IsType<MongoMatchStage>(stages[0]);
        var project = Assert.IsType<MongoProjectStage>(stages[^1]);
        Assert.Single(project.Projections);
        Assert.Equal("Name", project.Projections[0].Alias);
    }

    [Fact]
    public void No_projection_produces_no_project_stage()
    {
        var query = TestSelect();
        query.Select.AddPredicateConjunct(new MongoConstantExpression(true, null));

        var stages = new MongoSelectLowerer().Lower(query);

        Assert.DoesNotContain(stages, s => s is MongoProjectStage);
    }

    [Fact]
    public void Lowers_grouping_to_group_stage_after_match()
    {
        var query = TestSelect();
        query.Select.AddPredicateConjunct(new MongoConstantExpression(true, null));
        query.Select.Grouping = new MongoGrouping(
            new[] { new MongoGroupingKeyPart(null, new MongoFieldExpression(property: null!, elementName: "country")) },
            new[] { new MongoGroupAccumulator("Count", "$sum", null) });

        var stages = new MongoSelectLowerer().Lower(query);

        Assert.Collection(stages,
            s => Assert.IsType<MongoMatchStage>(s),
            s => Assert.IsType<MongoGroupStage>(s));
    }

    [Fact]
    public void Lowers_group_order_op_between_group_stage_and_flatten_project()
    {
        var query = TestSelect();
        query.Select.Grouping = new MongoGrouping(
            [new MongoGroupingKeyPart(null, new MongoFieldExpression(property: null!, elementName: "country"))],
            [new MongoGroupAccumulator("Count", "$sum", null)]);
        query.Select.AddProjection(new MongoProjection("Key", new MongoElementRefExpression("_id", typeof(string))));
        query.Select.AddProjection(new MongoProjection("Count", new MongoElementRefExpression("Count", typeof(int))));
        query.Select.GroupOrderOp = new MongoSortOp(
            [new MongoOrdering(new MongoElementRefExpression("Count", typeof(int)), Ascending: true)]);

        var stages = new MongoSelectLowerer().Lower(query);

        // GroupOrderOp's key names the $group's own accumulator output, already a top-level field, so a bare
        // $sort is emitted with no $addFields/$unset bracket.
        Assert.Collection(stages,
            s => Assert.IsType<MongoGroupStage>(s),
            s => Assert.IsType<MongoSortStage>(s),
            s => Assert.IsType<MongoProjectStage>(s));
    }

    [Fact]
    public void No_group_order_op_lowers_group_then_project_only()
    {
        var query = TestSelect();
        query.Select.Grouping = new MongoGrouping(
            [new MongoGroupingKeyPart(null, new MongoFieldExpression(property: null!, elementName: "country"))],
            [new MongoGroupAccumulator("Count", "$sum", null)]);
        query.Select.AddProjection(new MongoProjection("Key", new MongoElementRefExpression("_id", typeof(string))));

        var stages = new MongoSelectLowerer().Lower(query);

        Assert.Collection(stages,
            s => Assert.IsType<MongoGroupStage>(s),
            s => Assert.IsType<MongoProjectStage>(s));
    }

    [Fact]
    public void SetOperation_appends_union_stage_after_canonical_stages()
    {
        var operand = new MongoSelectDefinition(); // empty operand → no inner stages
        var query = TestSelect();
        query.Select.AppendSetOperation(new MongoSetOperation(MongoSetOperationKind.Concat, operand, "customers", query.CollectionExpression.EntityType));
        query.Select.IsSetOp = true;

        var stages = new MongoSelectLowerer().Lower(query);

        var union = Assert.IsType<MongoUnionWithStage>(Assert.Single(stages));
        Assert.Equal("customers", union.OperandCollectionName);
        Assert.False(union.Dedup);
        Assert.Empty(union.OperandStages);
    }

    [Fact]
    public void Union_sets_dedup_and_lowers_operand_predicate()
    {
        var operand = new MongoSelectDefinition();
        operand.AddPredicateConjunct(new MongoBinaryExpression(
            MongoBinaryOperator.Equal,
            new MongoFieldExpression(property: null!, elementName: "country"),
            new MongoConstantExpression("UK", null)));

        var query = TestSelect();
        query.Select.AppendSetOperation(new MongoSetOperation(MongoSetOperationKind.Union, operand, "customers", query.CollectionExpression.EntityType));
        query.Select.IsSetOp = true;

        var stages = new MongoSelectLowerer().Lower(query);

        var union = Assert.IsType<MongoUnionWithStage>(Assert.Single(stages));
        Assert.True(union.Dedup);
        Assert.IsType<MongoMatchStage>(Assert.Single(union.OperandStages));
    }

    [Fact]
    public void Outer_where_precedes_the_union_stage()
    {
        var operand = new MongoSelectDefinition();
        var query = TestSelect();
        query.Select.AddPredicateConjunct(new MongoConstantExpression(true, null));
        query.Select.AppendSetOperation(new MongoSetOperation(MongoSetOperationKind.Concat, operand, "customers", query.CollectionExpression.EntityType));
        query.Select.IsSetOp = true;

        var stages = new MongoSelectLowerer().Lower(query);

        Assert.Collection(stages,
            s => Assert.IsType<MongoMatchStage>(s),
            s => Assert.IsType<MongoUnionWithStage>(s));
    }

    //
    // At the ordinary position it would precede the $unionWith and join only source1's rows; the operand
    // pipeline lowers from OperandSelect.PipelineOps alone and never carries a lookup. End-to-end: NativeSetOpsTests.

    [Fact]
    public void SetOp_defers_the_collection_lookup_until_after_the_union_stage()
    {
        var (query, navigation) = TestReferenceSelect();
        var lookup = new LookupExpression(navigation); // collection nav, no ForceUnwind => IsNativeCollectionLookup
        query.AddLookup(lookup);
        query.Select.AddPredicateConjunct(new MongoConstantExpression(true, null));
        query.Select.AppendSetOperation(new MongoSetOperation(
            MongoSetOperationKind.Union, new MongoSelectDefinition(), "others", query.CollectionExpression.EntityType));
        query.Select.IsSetOp = true;

        var stages = new MongoSelectLowerer().Lower(query);

        Assert.Collection(stages,
            s => Assert.IsType<MongoMatchStage>(s),                                    // source1's own ops
            s => Assert.True(Assert.IsType<MongoUnionWithStage>(s).Dedup),             // the combine + dedup
            s => Assert.Same(lookup, Assert.IsType<MongoLookupStage>(s).Lookup));      // then, and only then, the join
    }

    [Fact]
    public void SetOp_emits_the_deferred_lookup_after_trailing_ops_and_before_the_projection()
    {
        // The deferred block keeps its relative slot: ops -> $lookup -> $project. A trailing Take pages the
        // combined stream before the join, and the $project still sees the joined array.
        var (query, navigation) = TestReferenceSelect();
        var lookup = new LookupExpression(navigation);
        query.AddLookup(lookup);
        query.Select.AppendSetOperation(new MongoSetOperation(
            MongoSetOperationKind.Concat, new MongoSelectDefinition(), "others", query.CollectionExpression.EntityType));
        query.Select.IsSetOp = true;
        query.Select.AppendLimit(new MongoConstantExpression(2, null)); // lands in TrailingOps (post-set-op)
        query.Select.AddProjection(new MongoProjection("Name", new MongoFieldExpression(property: null!, elementName: "Name")));

        var stages = new MongoSelectLowerer().Lower(query);

        Assert.Collection(stages,
            s => Assert.IsType<MongoUnionWithStage>(s),
            s => Assert.IsType<MongoLimitStage>(s),
            s => Assert.Same(lookup, Assert.IsType<MongoLookupStage>(s).Lookup),
            s => Assert.IsType<MongoProjectStage>(s));
    }

    [Fact]
    public void Non_set_op_lookup_position_is_unchanged()
    {
        // With no set op the lookup stays right after the ops and before the projection: the deferral is
        // set-op only.
        var (query, navigation) = TestReferenceSelect();
        var lookup = new LookupExpression(navigation);
        query.AddLookup(lookup);
        query.Select.AppendLimit(new MongoConstantExpression(2, null));
        query.Select.AddProjection(new MongoProjection("Name", new MongoFieldExpression(property: null!, elementName: "Name")));

        var stages = new MongoSelectLowerer().Lower(query);

        Assert.Collection(stages,
            s => Assert.IsType<MongoLimitStage>(s),
            s => Assert.Same(lookup, Assert.IsType<MongoLookupStage>(s).Lookup),
            s => Assert.IsType<MongoProjectStage>(s));
    }

    [Fact]
    public void UnwindSource_lowers_to_unwind_then_project_stage_in_order()
    {
        var query = TestSelect();
        query.Select.AddUnwindSource(MongoUnwindSource.Owned("Items", innerEntityType: null!));
        query.Select.AddProjection(new MongoProjection("Name", new MongoFieldExpression(property: null!, elementName: "Name")));
        query.Select.AddProjection(new MongoProjection("Price", new MongoFieldExpression(property: null!, elementName: "Items.Price")));

        var stages = new MongoSelectLowerer().Lower(query);

        Assert.Collection(stages,
            s => Assert.Equal("Items", Assert.IsType<MongoUnwindFieldStage>(s).ElementPath),
            s =>
            {
                var project = Assert.IsType<MongoProjectStage>(s);
                Assert.Equal(2, project.Projections.Count);
                Assert.Equal("Name", project.Projections[0].Alias);
                Assert.Equal("Price", project.Projections[1].Alias);
            });
    }

    // Owned keys are shadow properties not stored in the document, so the $unwind also carries the array ordinal
    // via includeArrayIndex (MongoReplaceRootStage.OrdinalField) for the $replaceRoot to merge in.

    [Fact]
    public void WholeElement_UnwindSource_lowers_to_unwind_then_replaceRoot_stage_in_order()
    {
        var query = TestSelect();
        var unwind = MongoUnwindSource.Owned("Items", innerEntityType: null!);
        unwind.WholeElement = true;
        query.Select.AddUnwindSource(unwind);

        var stages = new MongoSelectLowerer().Lower(query);

        Assert.Collection(stages,
            s =>
            {
                var unwindField = Assert.IsType<MongoUnwindFieldStage>(s);
                Assert.Equal("Items", unwindField.ElementPath);
                Assert.Equal(MongoReplaceRootStage.OrdinalField, unwindField.IncludeArrayIndex);
            },
            s => Assert.Equal("Items", Assert.IsType<MongoReplaceRootStage>(s).NewRoot));
    }

    private class SingleRefTarget
    {
        public ObjectId Id { get; set; }
    }

    private class SingleRefOwner
    {
        public ObjectId Id { get; set; }
        public ObjectId TargetId { get; set; }
        public SingleRefTarget? Target { get; set; }
    }

    private static (MongoQueryExpression Query, INavigation Navigation) TestSingleReferenceSelect()
    {
        using var db = SingleEntityDbContext.Create<SingleRefOwner>(mb =>
        {
            mb.Entity<SingleRefTarget>();
            mb.Entity<SingleRefOwner>().HasOne(p => p.Target).WithMany().HasForeignKey(p => p.TargetId);
        });
        var entityType = db.Model.FindEntityType(typeof(SingleRefOwner))!;
        return (new MongoQueryExpression(entityType), entityType.FindNavigation(nameof(SingleRefOwner.Target))!);
    }

    [Fact]
    public void A_reference_lookup_keyed_on_the_target_id_lowers_to_an_unwind_that_matches_at_most_one_document()
    {
        var (query, navigation) = TestSingleReferenceSelect();
        var lookup = new LookupExpression(navigation);
        query.AddLookup(lookup);

        var stages = new MongoSelectLowerer().Lower(query);

        Assert.Equal("_id", lookup.ForeignField);
        Assert.Collection(stages,
            s => Assert.Same(lookup, Assert.IsType<MongoLookupStage>(s).Lookup),
            s => Assert.True(Assert.IsType<MongoUnwindStage>(s).AtMostOneMatch));
    }

    [Fact]
    public void A_reference_lookup_not_keyed_on_the_target_id_keeps_a_plain_unwind()
    {
        var (query, navigation) = TestSingleReferenceSelect();
        var lookup = new LookupExpression(
            navigation.TargetEntityType, "Targets", localField: "TargetKey", foreignField: "OtherKey", alias: "_lookup_Target",
            forceUnwind: false);
        query.AddLookup(lookup);

        var stages = new MongoSelectLowerer().Lower(query);

        Assert.Collection(stages,
            s => Assert.Same(lookup, Assert.IsType<MongoLookupStage>(s).Lookup),
            s => Assert.False(Assert.IsType<MongoUnwindStage>(s).AtMostOneMatch));
    }

    // AppendLookupStages already appends $lookup+$unwind for a Reference UnwindSource, so no
    // MongoUnwindFieldStage should appear for this Kind.

    [Fact]
    public void Reference_UnwindSource_lowers_to_lookup_then_unwind_then_project_stage_in_order()
    {
        var (query, navigation) = TestReferenceSelect();
        // Inner-join semantics, as NativeSelectManyBinder sets at its registration sites.
        var lookup = new LookupExpression(navigation, forceUnwind: true) { PreserveNullAndEmptyArrays = false };
        query.AddLookup(lookup);
        query.Select.AddUnwindSource(MongoUnwindSource.Reference(
            LookupExpression.GetLookupAlias(navigation), navigation.TargetEntityType, lookup));
        query.Select.AddProjection(new MongoProjection("Name", new MongoFieldExpression(property: null!, elementName: "Name")));
        query.Select.AddProjection(new MongoProjection("Total", new MongoFieldExpression(property: null!, elementName: "_lookup_Children.Total")));

        var stages = new MongoSelectLowerer().Lower(query);

        Assert.Collection(stages,
            s => Assert.Same(lookup, Assert.IsType<MongoLookupStage>(s).Lookup),
            s =>
            {
                var unwind = Assert.IsType<MongoUnwindStage>(s);
                Assert.Same(lookup, unwind.Lookup);
                Assert.False(unwind.PreserveNullAndEmptyArrays);
            },
            s =>
            {
                var project = Assert.IsType<MongoProjectStage>(s);
                Assert.Equal(2, project.Projections.Count);
                Assert.Equal("Name", project.Projections[0].Alias);
                Assert.Equal("Total", project.Projections[1].Alias);
            });

        Assert.DoesNotContain(stages, s => s is MongoUnwindFieldStage);
    }

    // bare whole reference-entity SelectMany. AppendLookupStages emits $lookup + $unwind(preserve:false);
    // then a plain $replaceRoot (no $mergeObjects — a reference entity has a stored key) and no trailing $project.
    [Fact]
    public void WholeElement_Reference_UnwindSource_lowers_to_lookup_then_unwind_then_plain_replaceRoot()
    {
        var (query, navigation) = TestReferenceSelect();
        // Inner-join semantics, as NativeSelectManyBinder sets at its registration sites.
        var lookup = new LookupExpression(navigation, forceUnwind: true) { PreserveNullAndEmptyArrays = false };
        query.AddLookup(lookup);
        var unwind = MongoUnwindSource.Reference(
            LookupExpression.GetLookupAlias(navigation), navigation.TargetEntityType, lookup);
        unwind.WholeElement = true;
        query.Select.AddUnwindSource(unwind);

        var stages = new MongoSelectLowerer().Lower(query);

        Assert.Collection(stages,
            s => Assert.Same(lookup, Assert.IsType<MongoLookupStage>(s).Lookup),
            s =>
            {
                var u = Assert.IsType<MongoUnwindStage>(s);
                Assert.Same(lookup, u.Lookup);
                Assert.False(u.PreserveNullAndEmptyArrays);
            },
            s =>
            {
                var rr = Assert.IsType<MongoReplaceRootStage>(s);
                Assert.Equal(LookupExpression.GetLookupAlias(navigation), rr.NewRoot);
                Assert.False(rr.MergeOwnerKeySentinels);
            });
    }

    // Filtered-inner reference SelectMany (o.Refs.Where(r => r.Total > 100)): the Filter's $match goes after the
    // reference $unwind and before the $replaceRoot.
    [Fact]
    public void Reference_unwind_with_filter_emits_match_after_unwind_before_terminal()
    {
        var (query, navigation) = TestReferenceSelect();
        var lookup = new LookupExpression(navigation, forceUnwind: true);
        query.AddLookup(lookup);
        var unwind = MongoUnwindSource.Reference(
            LookupExpression.GetLookupAlias(navigation), navigation.TargetEntityType, lookup);
        unwind.WholeElement = true;
        unwind.Filter = new MongoBinaryExpression(
            MongoBinaryOperator.GreaterThan,
            new MongoFieldExpression(property: null!, elementName: "_lookup_Children.Total"),
            new MongoConstantExpression(100, forSerialization: null));
        query.Select.AddUnwindSource(unwind);

        var stages = new MongoSelectLowerer().Lower(query).ToList();

        var unwindIndex = stages.FindIndex(s => s is MongoUnwindStage);
        var matchIndex = stages.FindIndex(s => s is MongoMatchStage);
        var replaceRootIndex = stages.FindIndex(s => s is MongoReplaceRootStage);
        Assert.True(unwindIndex >= 0 && matchIndex > unwindIndex, "filter $match must follow the reference $unwind");
        Assert.True(replaceRootIndex > matchIndex, "filter $match must precede the $replaceRoot");
    }

    // A reference-collection-nav First/FirstOrDefault projection leaf is tagged PipelineKind.CorrelatedReducer
    // (its sub-pipeline narrows to 0-or-1). AppendLookupStages must emit $lookup + a left-outer $unwind rather
    // than throwing NativeTranslationNotSupportedException.
    [Fact]
    public void AppendLookupStages_emits_lookup_and_left_outer_unwind_for_CorrelatedReducer()
    {
        var (query, navigation) = TestReferenceSelect();
        var lookup = new LookupExpression(navigation) { PipelineKind = LookupPipelineKind.CorrelatedReducer };
        lookup.PipelineStages.Add(new BsonDocument("$limit", 1));
        query.AddLookup(lookup);

        var stages = new MongoSelectLowerer().Lower(query);

        Assert.Collection(stages,
            s => Assert.Same(lookup, Assert.IsType<MongoLookupStage>(s).Lookup),
            s =>
            {
                var unwind = Assert.IsType<MongoUnwindStage>(s);
                Assert.Same(lookup, unwind.Lookup);
                Assert.True(unwind.PreserveNullAndEmptyArrays);
            });
    }

    // A reference Include with a trailing collection ThenInclude (Orders.Include(o => o.Customer.Orders)): the
    // collection lookup's LocalField/As are prefixed with the reference lookup's alias
    // ("_lookup_Mid.Something"/"_lookup_Mid._lookup_Leaves"). AppendLookupStages must accept this transitive
    // collection lookup as a plain $lookup (no $unwind, nested under the reference's alias), like a root-level
    // collection Include.

    private class TransitiveLeaf
    {
        public ObjectId Id { get; set; }
        public ObjectId MidId { get; set; }
    }

    private class TransitiveMid
    {
        public ObjectId Id { get; set; }
        public List<TransitiveLeaf> Leaves { get; set; } = [];
    }

    private class TransitiveRoot
    {
        public ObjectId Id { get; set; }
        public ObjectId MidId { get; set; }
        public TransitiveMid? Mid { get; set; }
    }

    private static (MongoQueryExpression Query, LookupExpression ReferenceLookup, LookupExpression CollectionLookup)
        TestTransitiveCollectionSelect()
    {
        using var db = SingleEntityDbContext.Create<TransitiveRoot>(mb =>
        {
            mb.Entity<TransitiveLeaf>();
            mb.Entity<TransitiveMid>().HasMany(m => m.Leaves).WithOne().HasForeignKey(l => l.MidId);
            mb.Entity<TransitiveRoot>().HasOne(r => r.Mid).WithMany().HasForeignKey(r => r.MidId);
        });
        var rootType = db.Model.FindEntityType(typeof(TransitiveRoot))!;
        var midType = db.Model.FindEntityType(typeof(TransitiveMid))!;
        var referenceNavigation = rootType.FindNavigation(nameof(TransitiveRoot.Mid))!;
        var collectionNavigation = midType.FindNavigation(nameof(TransitiveMid.Leaves))!;

        var referenceLookup = new LookupExpression(referenceNavigation, forceUnwind: true) { PreserveNullAndEmptyArrays = true };
        var collectionLookup = new LookupExpression(collectionNavigation)
        {
            LocalField = $"{referenceLookup.As}.{new LookupExpression(collectionNavigation).LocalField}",
            As = $"{referenceLookup.As}.{LookupExpression.GetLookupAlias(collectionNavigation)}"
        };

        var query = new MongoQueryExpression(rootType);
        query.AddLookup(referenceLookup);
        query.AddLookup(collectionLookup);

        return (query, referenceLookup, collectionLookup);
    }

    [Fact]
    public void AppendLookupStages_emits_a_plain_lookup_for_a_collection_ThenIncluded_off_a_reference()
    {
        var (query, referenceLookup, collectionLookup) = TestTransitiveCollectionSelect();

        var stages = new MongoSelectLowerer().Lower(query);

        Assert.Collection(stages,
            s =>
            {
                Assert.Same(referenceLookup, Assert.IsType<MongoLookupStage>(s).Lookup);
            },
            s =>
            {
                var unwind = Assert.IsType<MongoUnwindStage>(s);
                Assert.Same(referenceLookup, unwind.Lookup);
            },
            s =>
            {
                Assert.Same(collectionLookup, Assert.IsType<MongoLookupStage>(s).Lookup);
            });

        // No $unwind for the collection lookup itself — it stays a nested array.
        Assert.Single(stages.OfType<MongoUnwindStage>());
    }

    // AddLookup's dedup-by-alias must merge a later pipeline-bearing registration into the existing entry, not
    // swap the slot: a swap loses ForceUnwind, PreserveNullAndEmptyArrays and InjectAfterRoot, and orphans other
    // holders of the original object (e.g. JoinInfo.Lookup).
    [Fact]
    public void AddLookup_merges_a_pipeline_bearing_registration_into_the_existing_entry_without_losing_its_own_attributes()
    {
        var (query, navigation) = TestReferenceSelect();

        // First registration: no pipeline, but with attributes a swap would lose (as a join's JoinInfo.Lookup or
        // a projected-Count leaf would register).
        var existing = new LookupExpression(navigation, forceUnwind: true)
        {
            PreserveNullAndEmptyArrays = false,
            InjectAfterRoot = true
        };
        query.AddLookup(existing);

        // Second registration: same alias, carrying a pipeline (like a ThenInclude's nested $lookup).
        var incoming = new LookupExpression(navigation) { PipelineKind = LookupPipelineKind.NestedInclude };
        incoming.PipelineStages.Add(new BsonDocument("$match", new BsonDocument("x", 1)));
        query.AddLookup(incoming);

        var stored = Assert.Single(query.GetPendingLookups());

        Assert.Same(existing, stored);
        Assert.True(stored.ForceUnwind);
        Assert.False(stored.PreserveNullAndEmptyArrays);
        Assert.True(stored.InjectAfterRoot);

        // The incoming pipeline must still land on the survivor.
        Assert.True(stored.HasPipeline);
        Assert.Equal(LookupPipelineKind.NestedInclude, stored.PipelineKind);
        Assert.Single(stored.PipelineStages);
    }

    // Filtered-inner owned SelectMany: the kind-agnostic Filter $match goes after the owned $unwind and before
    // the $project / $replaceRoot.
    [Fact]
    public void Owned_UnwindSource_with_filter_lowers_match_after_unwind_before_project()
    {
        var query = TestSelect();
        var unwind = MongoUnwindSource.Owned("Items", innerEntityType: null!);
        unwind.Filter = new MongoConstantExpression(true, null);
        query.Select.AddUnwindSource(unwind);
        query.Select.AddProjection(new MongoProjection("X", new MongoConstantExpression(1, null)));

        var stages = new MongoSelectLowerer().Lower(query).ToList();

        var unwindIndex = stages.FindIndex(s => s is MongoUnwindFieldStage);
        var matchIndex = stages.FindIndex(s => s is MongoMatchStage);
        var projectIndex = stages.FindIndex(s => s is MongoProjectStage);
        Assert.True(unwindIndex >= 0 && matchIndex > unwindIndex, "filter $match must follow the owned $unwind");
        Assert.True(projectIndex > matchIndex, "filter $match must precede the $project");
    }

    [Fact]
    public void Owned_WholeElement_UnwindSource_with_filter_lowers_match_after_unwind_before_replaceRoot()
    {
        var query = TestSelect();
        var unwind = MongoUnwindSource.Owned("Items", innerEntityType: null!);
        unwind.WholeElement = true;
        unwind.Filter = new MongoConstantExpression(true, null);
        query.Select.AddUnwindSource(unwind);

        var stages = new MongoSelectLowerer().Lower(query).ToList();

        var unwindIndex = stages.FindIndex(s => s is MongoUnwindFieldStage);
        var matchIndex = stages.FindIndex(s => s is MongoMatchStage);
        var replaceRootIndex = stages.FindIndex(s => s is MongoReplaceRootStage);
        Assert.True(unwindIndex >= 0 && matchIndex > unwindIndex, "filter $match must follow the owned $unwind");
        Assert.True(replaceRootIndex > matchIndex, "filter $match must precede the $replaceRoot");
    }

    [Fact]
    public void Trailing_ops_lower_after_the_set_op_stage()
    {
        var query = TestSelect();
        // source1's own pre-set-op predicate:
        query.Select.AddPredicateConjunct(new MongoConstantExpression(true, null));
        query.Select.AppendSetOperation(new MongoSetOperation(
            MongoSetOperationKind.Union, new MongoSelectDefinition(), "customers", query.CollectionExpression.EntityType));
        query.Select.IsSetOp = true;
        // post-set-op (trailing) sort — routes to TrailingOps because SetOperation is now attached:
        query.Select.StartOrReplaceSort(new MongoOrdering(FieldRef(query, "A"), true));

        var stages = new MongoSelectLowerer().Lower(query);

        // $match (pre-set-op) → $unionWith (set op) → $sort (trailing), in that order.
        Assert.Collection(stages,
            s => Assert.IsType<MongoMatchStage>(s),
            s => Assert.IsType<MongoUnionWithStage>(s),
            s => Assert.IsType<MongoSortStage>(s));
    }

    [Fact]
    public void Trailing_cardinality_lowers_after_the_set_op_stage()
    {
        var query = TestSelect();
        query.Select.AppendSetOperation(new MongoSetOperation(
            MongoSetOperationKind.Intersect, new MongoSelectDefinition(), "customers", query.CollectionExpression.EntityType));
        query.Select.IsSetOp = true;
        query.Select.Cardinality = MongoCardinality.ForAggregate(
            MongoAggregateOperator.Count, selector: null, MongoEmptyAggregateBehavior.DefaultValue,
            emptyValue: 0, typeof(int), presenceOnly: false, presentValue: null);

        var stages = new MongoSelectLowerer().Lower(query);

        // set-difference stage (Intersect/Except) → $count. The lowerer must not return early after the set-op
        // stage.
        Assert.Collection(stages,
            s => Assert.IsType<MongoSetDifferenceStage>(s),
            s => Assert.IsType<MongoCountStage>(s));
    }

    [Fact]
    public void Count_lowers_to_a_single_count_stage()
    {
        var query = TestSelect();
        query.Select.Cardinality = MongoCardinality.ForAggregate(
            MongoAggregateOperator.Count, selector: null, MongoEmptyAggregateBehavior.DefaultValue,
            emptyValue: 0, typeof(int), presenceOnly: false, presentValue: null);

        var stages = new MongoSelectLowerer().Lower(query);

        Assert.Collection(stages, s => Assert.IsType<MongoCountStage>(s));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Any_and_All_lower_to_limit_one_then_a_sentinel_only_project(bool isAny)
    {
        var op = isAny ? MongoAggregateOperator.Any : MongoAggregateOperator.All;
        var query = TestSelect();
        query.Select.Cardinality = MongoCardinality.ForAggregate(
            op, selector: null, MongoEmptyAggregateBehavior.DefaultValue,
            emptyValue: !isAny, typeof(bool), presenceOnly: true, presentValue: isAny);

        var stages = new MongoSelectLowerer().Lower(query);

        // $limit 1 stops the scan at the first survivor; the trailing $project returns a sentinel, not the document.
        Assert.Collection(stages,
            s => Assert.Equal(1, ((MongoConstantExpression)Assert.IsType<MongoLimitStage>(s).Limit).Value),
            s =>
            {
                var project = Assert.IsType<MongoProjectStage>(s);
                Assert.Equal(BsonValueSerializer.ScalarField, Assert.Single(project.Projections).Alias);
            });
    }

    [Fact]
    public void Computed_sort_key_lowers_to_set_sort_unset()
    {
        var query = TestSelect();
        var sum = new MongoBinaryExpression(
            MongoBinaryOperator.Add,
            new MongoElementRefExpression("A", typeof(int)),
            new MongoElementRefExpression("B", typeof(int)));
        query.Select.StartOrReplaceSort(new MongoOrdering(sum, Ascending: true));

        var stages = new MongoSelectLowerer().Lower(query);

        var addFields = Assert.IsType<MongoAddFieldsStage>(stages[0]);
        var sort = Assert.IsType<MongoSortStage>(stages[1]);
        var unset = Assert.IsType<MongoUnsetStage>(stages[2]);

        var synthetic = Assert.Single(addFields.Fields).Alias;
        Assert.Same(sum, Assert.Single(addFields.Fields).Expression);
        Assert.Equal(synthetic, Assert.IsType<MongoElementRefExpression>(Assert.Single(sort.Orderings).KeySelector).Path);
        Assert.Equal(synthetic, Assert.Single(unset.FieldNames));
        Assert.StartsWith("__sort", synthetic);
    }

    [Fact]
    public void A_sort_with_only_field_keys_emits_a_bare_sort_and_no_set()
    {
        // A $set before a $sort disqualifies index-backed sorting even when every key is an indexed field path
        // ({$sort:{A:1}} is IXSCAN; the same sort after a $set is COLLSCAN).
        var query = TestSelect();
        query.Select.StartOrReplaceSort(new MongoOrdering(FieldRef(query, "A"), Ascending: true));

        var stages = new MongoSelectLowerer().Lower(query);

        Assert.IsType<MongoSortStage>(Assert.Single(stages));
        Assert.DoesNotContain(stages, s => s is MongoAddFieldsStage or MongoUnsetStage);
    }

    [Fact]
    public void A_mixed_sort_computes_only_the_computed_key_and_leaves_the_field_key_a_plain_path()
    {
        var query = TestSelect();
        var product = new MongoBinaryExpression(
            MongoBinaryOperator.Multiply,
            new MongoElementRefExpression("A", typeof(int)),
            new MongoElementRefExpression("B", typeof(int)));
        query.Select.StartOrReplaceSort(new MongoOrdering(FieldRef(query, "A"), Ascending: true));
        query.Select.AppendThenBy(new MongoOrdering(product, Ascending: false));

        var stages = new MongoSelectLowerer().Lower(query);

        var addFields = Assert.IsType<MongoAddFieldsStage>(stages[0]);
        var sort = Assert.IsType<MongoSortStage>(stages[1]);
        Assert.Single(addFields.Fields);                                   // only the computed key is materialized
        Assert.Equal(2, sort.Orderings.Count);
        Assert.IsType<MongoFieldExpression>(sort.Orderings[0].KeySelector);  // the field key stays a plain path
        Assert.IsType<MongoElementRefExpression>(sort.Orderings[1].KeySelector);
        Assert.False(sort.Orderings[1].Ascending);                          // direction is preserved per ordering
    }

    [Fact]
    public void Two_computed_keys_in_one_sort_get_distinct_names_and_one_set_and_one_unset()
    {
        var query = TestSelect();
        query.Select.StartOrReplaceSort(new MongoOrdering(Sum(), Ascending: true));
        query.Select.AppendThenBy(new MongoOrdering(Product(), Ascending: true));

        var stages = new MongoSelectLowerer().Lower(query);

        var addFields = Assert.IsType<MongoAddFieldsStage>(stages[0]);
        Assert.Equal(2, addFields.Fields.Count);
        Assert.Equal(2, addFields.Fields.Select(f => f.Alias).Distinct().Count());
        Assert.IsType<MongoSortStage>(stages[1]);
        Assert.Equal(2, Assert.IsType<MongoUnsetStage>(stages[2]).FieldNames.Count);
        Assert.Equal(3, stages.Count);   // ONE $set and ONE $unset per sort stage, not one per ordering
    }

    [Fact]
    public void Synthetic_names_are_stable_across_repeated_lowering_of_the_same_query()
    {
        // Names must be deterministic, or AssertMql baselines differ between sync and async twins.
        var first = new MongoSelectLowerer().Lower(BuildComputedSortQuery());
        var second = new MongoSelectLowerer().Lower(BuildComputedSortQuery());

        Assert.Equal(
            Assert.IsType<MongoAddFieldsStage>(first[0]).Fields[0].Alias,
            Assert.IsType<MongoAddFieldsStage>(second[0]).Fields[0].Alias);

        // Two instances only pin per-run stability; the same instance lowering twice pins that the allocator is
        // rebuilt on every Lower call.
        var lowerer = new MongoSelectLowerer();
        var third = lowerer.Lower(BuildComputedSortQuery());
        var fourth = lowerer.Lower(BuildComputedSortQuery());

        Assert.Equal(
            Assert.IsType<MongoAddFieldsStage>(third[0]).Fields[0].Alias,
            Assert.IsType<MongoAddFieldsStage>(fourth[0]).Fields[0].Alias);
    }

    [Fact]
    public void A_synthetic_name_colliding_with_a_mapped_element_name_is_skipped()
    {
        // $set silently overwrites a same-named field (the hazard IsWholeElementRepresentable guards on the owned
        // $mergeObjects path).
        var query = TestSelectWithReservedElementName();   // maps a property to element name "__sort0"

        query.Select.StartOrReplaceSort(new MongoOrdering(Sum(), Ascending: true));

        var stages = new MongoSelectLowerer().Lower(query);

        Assert.NotEqual("__sort0", Assert.Single(Assert.IsType<MongoAddFieldsStage>(stages[0]).Fields).Alias);
    }

    [Fact]
    public void A_synthetic_name_colliding_with_an_owned_navigations_containing_element_name_is_skipped()
    {
        // Pins the embedded-navigation arm of TopLevelElementNames independently of the scalar-property arm.
        var query = TestSelectWithReservedEmbeddedElementName();   // owned nav's containing element name is "__sort0"

        query.Select.StartOrReplaceSort(new MongoOrdering(Sum(), Ascending: true));

        var stages = new MongoSelectLowerer().Lower(query);

        Assert.NotEqual("__sort0", Assert.Single(Assert.IsType<MongoAddFieldsStage>(stages[0]).Fields).Alias);
    }

    [Fact]
    public void A_synthetic_name_colliding_with_a_complex_propertys_element_name_is_skipped()
    {
        // GetProperties() doesn't see a ComplexProperty's top-level slot — the hazard IsWholeElementRepresentable's
        // third guard arm covers on the owned $mergeObjects path.
        var query = TestSelectWithReservedComplexElementName();   // complex property's element name is "__sort0"

        query.Select.StartOrReplaceSort(new MongoOrdering(Sum(), Ascending: true));

        var stages = new MongoSelectLowerer().Lower(query);

        Assert.NotEqual("__sort0", Assert.Single(Assert.IsType<MongoAddFieldsStage>(stages[0]).Fields).Alias);
    }

    private class StubEntityDerived : StubEntity
    {
        public int Special { get; set; }
    }

    // A query over the TPH base whose derived sibling maps a property onto "__sort0". TPH types share one document
    // namespace, but GetProperties() on the base omits derived members, so the reserved set must walk
    // GetDerivedTypesInclusive().
    private static MongoQueryExpression TestSelectWithReservedDerivedElementName()
    {
        using var db = SingleEntityDbContext.Create<StubEntity>(
            mb => mb.Entity<StubEntityDerived>().Property(x => x.Special).HasElementName("__sort0"));
        var entityType = db.Model.FindEntityType(typeof(StubEntity))!;
        return new MongoQueryExpression(entityType);
    }

    private class OtherStubEntity
    {
        public ObjectId Id { get; set; }
        public string Other { get; set; } = "";
    }

    // An outer entity type reserving nothing, with a set-op operand type mapping a property onto "__sort0". The
    // operand's ops lower through the same allocator into the nested $unionWith pipeline.
    private static (MongoQueryExpression Query, IEntityType OperandEntityType) TestSelectWithReservedOperandElementName()
    {
        using var db = SingleEntityDbContext.Create<StubEntity>(
            mb => mb.Entity<OtherStubEntity>().Property(x => x.Other).HasElementName("__sort0"));
        return (new MongoQueryExpression(db.Model.FindEntityType(typeof(StubEntity))!),
            db.Model.FindEntityType(typeof(OtherStubEntity))!);
    }

    [Fact]
    public void A_synthetic_name_colliding_with_a_TPH_derived_types_element_name_is_skipped()
    {
        // End-to-end (NativeComputedSortTests.Synthetic_sort_field_does_not_clobber_a_TPH_derived_types_own_element):
        // the $set clobbered the derived element and $unset removed it, so derived rows failed to materialize.
        var query = TestSelectWithReservedDerivedElementName();

        query.Select.StartOrReplaceSort(new MongoOrdering(Sum(), Ascending: true));

        var stages = new MongoSelectLowerer().Lower(query);

        Assert.NotEqual("__sort0", Assert.Single(Assert.IsType<MongoAddFieldsStage>(stages[0]).Fields).Alias);
    }

    [Fact]
    public void A_synthetic_name_colliding_with_a_set_op_operands_own_element_name_is_skipped()
    {
        // End-to-end: NativeComputedSortTests.Synthetic_sort_field_does_not_clobber_a_set_op_operands_own_element.
        // Only reading the operand's entity type can keep this allocation off "__sort0".
        var (query, operandEntityType) = TestSelectWithReservedOperandElementName();

        var operand = new MongoSelectDefinition();
        operand.StartOrReplaceSort(new MongoOrdering(Sum(), Ascending: true));
        query.Select.AppendSetOperation(new MongoSetOperation(
            MongoSetOperationKind.Union, operand, "others", operandEntityType));
        query.Select.IsSetOp = true;

        var stages = new MongoSelectLowerer().Lower(query);

        var union = Assert.IsType<MongoUnionWithStage>(Assert.Single(stages));
        Assert.NotEqual("__sort0",
            Assert.Single(Assert.IsType<MongoAddFieldsStage>(union.OperandStages[0]).Fields).Alias);
    }

    // (outer, set-op operand, trailing); a fresh allocator at any of them would produce a duplicate "__sort0".

    [Fact]
    public void Computed_sort_in_a_set_op_operand_gets_a_distinct_synthetic_name_from_the_outer_querys()
    {
        var query = TestSelect();
        // Outer query's own PipelineOps (recorded BEFORE the set op is attached):
        query.Select.StartOrReplaceSort(new MongoOrdering(Sum(), Ascending: true));

        // The operand's own select, populated independently of the outer query:
        var operand = new MongoSelectDefinition();
        operand.StartOrReplaceSort(new MongoOrdering(Product(), Ascending: true));

        query.Select.AppendSetOperation(new MongoSetOperation(MongoSetOperationKind.Union, operand, "customers", query.CollectionExpression.EntityType));
        query.Select.IsSetOp = true;

        var stages = new MongoSelectLowerer().Lower(query);

        // Outer: $set, $sort, $unset, then $unionWith (whose own OperandStages are $set, $sort, $unset).
        var outerAddFields = Assert.IsType<MongoAddFieldsStage>(stages[0]);
        var union = Assert.IsType<MongoUnionWithStage>(stages[3]);
        var operandAddFields = Assert.IsType<MongoAddFieldsStage>(union.OperandStages[0]);

        // The $unset must be inside the operand's nested pipeline: a synthetic field left on operand documents
        // would join Union's $group{_id:"$$ROOT"} dedup key and change set semantics.
        Assert.IsType<MongoUnsetStage>(union.OperandStages[2]);

        var outerName = Assert.Single(outerAddFields.Fields).Alias;
        var operandName = Assert.Single(operandAddFields.Fields).Alias;
        Assert.NotEqual(outerName, operandName);
    }

    [Fact]
    public void Computed_sort_in_TrailingOps_gets_a_distinct_synthetic_name_from_the_outer_querys()
    {
        var query = TestSelect();
        // Outer query's own PipelineOps (recorded BEFORE the set op is attached):
        query.Select.StartOrReplaceSort(new MongoOrdering(Sum(), Ascending: true));

        query.Select.AppendSetOperation(new MongoSetOperation(
            MongoSetOperationKind.Union, new MongoSelectDefinition(), "customers", query.CollectionExpression.EntityType));
        query.Select.IsSetOp = true;

        // Post-set-op (trailing) sort — routes to TrailingOps because SetOperation is now attached:
        query.Select.StartOrReplaceSort(new MongoOrdering(Product(), Ascending: true));

        var stages = new MongoSelectLowerer().Lower(query);

        // $set/$sort/$unset (outer) → $unionWith → $set/$sort/$unset (trailing).
        var outerAddFields = Assert.IsType<MongoAddFieldsStage>(stages[0]);
        Assert.IsType<MongoUnionWithStage>(stages[3]);
        var trailingAddFields = Assert.IsType<MongoAddFieldsStage>(stages[4]);

        var outerName = Assert.Single(outerAddFields.Fields).Alias;
        var trailingName = Assert.Single(trailingAddFields.Fields).Alias;
        Assert.NotEqual(outerName, trailingName);
    }

    // Last()/LastOrDefault() with no OrderBy has no sort to flip, but is native via
    // $group{_id:null,_last:{$last:"$$ROOT"}} + $replaceRoot, as the driver-LINQ fallback does (see
    // NorthwindIncludeQueryMongoTest.Include_collection_with_last_no_orderby).
    [Fact]
    public void Last_with_no_explicit_order_binds_natively_via_group_last_and_replace_root()
    {
        var query = TestSelect();

        var bound = NativeCardinalityBinder.TryBindReducer(query, MongoReducerKind.Last, typeof(StubEntity));

        Assert.True(bound);

        var stages = new MongoSelectLowerer().Lower(query);

        var lastRow = Assert.IsType<MongoLastRowStage>(Assert.Single(stages, s => s is MongoLastRowStage));
        var replaceRoot = Assert.IsType<MongoReplaceRootStage>(Assert.Single(stages, s => s is MongoReplaceRootStage));
        Assert.Equal("_last", replaceRoot.NewRoot);
        Assert.False(replaceRoot.MergeOwnerKeySentinels);
        Assert.True(Array.IndexOf(stages.ToArray(), lastRow) < Array.IndexOf(stages.ToArray(), replaceRoot));
    }
}
