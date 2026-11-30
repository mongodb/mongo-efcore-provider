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

using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query;
#if EF11
using Microsoft.EntityFrameworkCore.Query.Inheritance;
#endif

namespace MongoDB.EntityFrameworkCore.SpecificationTests;

public class MongoComplianceTest : ComplianceTestBase
{
    // Test bases from Microsoft.EntityFrameworkCore.Specification.Tests that have not yet been
    // overridden for the MongoDB provider. As tests are implemented they should be removed from
    // this list so that the compliance test enforces continued coverage of newly added
    // specification tests.
    protected override ICollection<Type> IgnoredTestBases { get; } =
    [
        // Provider-wide non-query test bases (present across EF8/EF9/EF10).
        typeof(BadDataJsonDeserializationTestBase),
        typeof(ComplexTypesTrackingTestBase<>),
        typeof(CompositeKeyEndToEndTestBase<>),
        typeof(ConcurrencyDetectorDisabledTestBase<>),
        typeof(ConcurrencyDetectorEnabledTestBase<>),
        typeof(ConcurrencyDetectorTestBase<>),
        typeof(ConferencePlannerTestBase<>),
        typeof(ConvertToProviderTypesTestBase<>),
        typeof(CustomConvertersTestBase<>),
        typeof(DataAnnotationTestBase<>),
        typeof(DataBindingTestBase<>),
        typeof(EntityFrameworkServiceCollectionExtensionsTestBase),
        typeof(FieldMappingTestBase<>),
        typeof(FieldsOnlyLoadTestBase<>),
        typeof(FindTestBase<>),
        typeof(GraphUpdatesTestBase<>),
        typeof(InterceptionTestBase),
        typeof(JsonTypesTestBase),
        typeof(KeysWithConvertersTestBase<>),
        typeof(LazyLoadProxyTestBase<>),
        typeof(LoadTestBase<>),
        typeof(LoggingTestBase),
        typeof(ManyToManyFieldsLoadTestBase<>),
        typeof(ManyToManyLoadTestBase<>),
        typeof(ManyToManyTrackingTestBase<>),
        typeof(MaterializationInterceptionTestBase<>),
        typeof(ModelBuilding101TestBase),
        typeof(MonsterFixupTestBase<>),
        typeof(MusicStoreTestBase<>),
        typeof(NotificationEntitiesTestBase<>),
        typeof(OptimisticConcurrencyTestBase<,>),
        typeof(OverzealousInitializationTestBase<>),
        typeof(OwnedEntityQueryTestBase),
        typeof(PropertyValuesTestBase<>),
        typeof(ProxyGraphUpdatesTestBase<>),
        typeof(QueryExpressionInterceptionTestBase),
        typeof(SaveChangesInterceptionTestBase),
        typeof(SeedingTestBase),
        typeof(SerializationTestBase<>),
        typeof(SharedTypeQueryTestBase),
        typeof(SingletonInterceptorsTestBase<>),
        typeof(SpatialTestBase<>),
        typeof(StoreGeneratedFixupTestBase<>),
        typeof(StoreGeneratedTestBase<>),
        typeof(ValueConvertersEndToEndTestBase<>),
        typeof(WithConstructorsTestBase<>),

        // Query test bases (present across EF8/EF9/EF10).
        typeof(ComplexNavigationsCollectionsQueryTestBase<>),
        typeof(ComplexNavigationsCollectionsSharedTypeQueryTestBase<>),
        typeof(ComplexNavigationsQueryTestBase<>),
        typeof(ComplexNavigationsSharedTypeQueryTestBase<>),
        typeof(ComplexTypeQueryTestBase<>),
        typeof(CompositeKeysQueryTestBase<>),
        typeof(Ef6GroupByTestBase<>),
        typeof(FilteredQueryTestBase<>),
        typeof(FiltersInheritanceQueryTestBase<>),
        typeof(FunkyDataQueryTestBase<>),
        typeof(GearsOfWarQueryTestBase<>),
        typeof(IncludeOneToOneTestBase<>),
        typeof(InheritanceQueryTestBase<>),
        typeof(InheritanceRelationshipsQueryTestBase<>),
#if EF11
        // Complex type inheritance is not supported; tracked under EF-168 (Complex Type support)
        typeof(InheritanceComplexTypesQueryTestBase<>),
#endif
        typeof(ManyToManyNoTrackingQueryTestBase<>),
        typeof(ManyToManyQueryTestBase<>),
#if !EF11
        typeof(NonSharedPrimitiveCollectionsQueryTestBase),
#endif
        typeof(NullKeysTestBase<>),
        typeof(OwnedQueryTestBase<>),
        typeof(PrimitiveCollectionsQueryTestBase<>),
        typeof(QueryFilterFuncletizationTestBase<>),
        typeof(QueryTestBase<>),
        typeof(SpatialQueryTestBase<>),
        typeof(AdHocAdvancedMappingsQueryTestBase),
#if !EF11
        typeof(AdHocComplexTypeQueryTestBase),
#endif

#if EF8
        // EF8-only test bases.
        typeof(ManyToManyHeterogeneousQueryTestBase),
        typeof(SimpleQueryTestBase),
        typeof(UpdatesTestBase<>),
#endif

#if !EF8
        // Test bases added in EF9+.
#if !EF11
        typeof(AdHocManyToManyQueryTestBase),
#endif
        typeof(AdHocMiscellaneousQueryTestBase),
        typeof(AdHocNavigationsQueryTestBase),
        typeof(AdHocQueryFiltersQueryTestBase),
        // Bulk ExecuteUpdate/ExecuteDelete ARE supported (EF9+) for a single collection scoped by Where /
        // ordering / Distinct / paging / OfType narrowing, with scalar setters, and that support DOES honour
        // HasQueryFilter -- see
        // FunctionalTests/Query/BulkOperationsQueryFilterTests.cs, which pins soft-delete and multi-tenant
        // filters on both the single-command and two-phase execution strategies. Each suite below is
        // excluded for its own verified reason (not a single blanket claim):
        //
        // Defines no test methods of its own -- it is only the shared AssertDelete/AssertUpdate helper base
        // that NorthwindBulkUpdatesTestBase<>, InheritanceBulkUpdatesTestBase<>, and
        // FiltersInheritanceBulkUpdatesTestBase<> derive from (NonSharedModelBulkUpdatesTestBase does NOT --
        // it derives from NonSharedModelTestBase instead and defines its own like-named helpers).
        // NorthwindBulkUpdatesMongoTest already derives from it transitively, so it is already satisfied by
        // ComplianceTestBase's reflection check (verified empirically: temporarily removing this line does
        // not fail All_test_bases_must_be_implemented). Left ignored here defensively/for documentation.
        typeof(Microsoft.EntityFrameworkCore.BulkUpdates.BulkUpdatesTestBase<>),
        // Requires a whole new InheritanceModel fixture (Animal/Bird/Eagle/Kiwi/Plant/Country) that does not
        // exist anywhere in this project -- verified by listing SpecificationTests/Query/ directly (28 files:
        // 24 Northwind*, plus AdHocJsonQueryMongoTest.cs, VectorSearchMongoTest.cs, VectorSearchExactMongoTest.cs,
        // and VectorSearchMongoTestBase.cs; none provides an entity-hierarchy fixture) -- see Task 20's
        // assessment for the size of that gap. Even once built, Delete_where_using_hierarchy(_derived) and
        // Update_where_using_hierarchy(_derived) are cross-collection navigation subqueries over
        // Country.Animals, outside the supported single-collection subset regardless of the fixture. The
        // behaviour this suite's name is actually about -- a bulk operation honouring HasQueryFilter -- is
        // covered directly by BulkOperationsQueryFilterTests instead.
#if EF11
        typeof(Microsoft.EntityFrameworkCore.BulkUpdates.Inheritance.FiltersInheritanceBulkUpdatesTestBase<>),
#else
        typeof(Microsoft.EntityFrameworkCore.BulkUpdates.FiltersInheritanceBulkUpdatesTestBase<>),
#endif
        // Same missing InheritanceModel fixture as FiltersInheritanceBulkUpdatesTestBase<> above (it is
        // parameterized by the same InheritanceBulkUpdatesFixtureBase, just without EnableFilters); this is
        // NOT a TPT/TPC mapping-strategy limitation -- mapping strategy is a fixture-level choice orthogonal
        // to this test base, and a TPH-only fixture (matching how this provider maps hierarchies) would be an
        // equally valid instantiation of it. It is excluded for the same two reasons as the Filters variant:
        // the missing fixture, and cross-collection navigation cases over Country.Animals.
#if EF11
        typeof(Microsoft.EntityFrameworkCore.BulkUpdates.Inheritance.InheritanceBulkUpdatesTestBase<>),
#else
        typeof(Microsoft.EntityFrameworkCore.BulkUpdates.InheritanceBulkUpdatesTestBase<>),
#endif
        // Read all 11 cases individually rather than assuming a single reason covers the suite: 8 of them
        // (Delete_aggregate_root_when_eager_loaded_owned_collection,
        // Delete_with_owned_collection_and_non_natively_translatable_query,
        // Delete_aggregate_root_when_table_sharing_with_owned, Replace_ColumnExpression_in_column_setter,
        // Update_non_owned_property_on_entity_with_owned(2), Update_non_owned_property_on_entity_with_owned_in_join,
        // Update_owned_and_non_owned_properties_with_table_sharing) use an OwnsOne/OwnsMany owned-collection
        // or table-sharing model with no document-model equivalent here. The remaining 3
        // (Delete_entity_with_auto_include, Delete_predicate_based_on_optional_navigation,
        // Update_with_alias_uniquification_in_setter_subquery) use plain (non-owned) two-entity models with a
        // reference/collection navigation -- AutoInclude, a predicate reaching through a navigation, and a
        // Sum() subquery over a related collection in the setter, respectively -- so they are out of scope
        // for the ordinary cross-collection-navigation reason instead, not the owned/table-sharing one.
        typeof(Microsoft.EntityFrameworkCore.BulkUpdates.NonSharedModelBulkUpdatesTestBase),
        // NorthwindBulkUpdatesTestBase is now implemented by NorthwindBulkUpdatesMongoTest: the supported
        // single-collection Where-scoped scalar cases, as well as OrderBy/Distinct-scoped cases (which do not
        // affect which documents match and so stay on the single-command path) and Skip/Take/OfType-scoped
        // cases (executed via the two-phase _id-projection path), call base and pass; everything outside that
        // subset (joins, set ops, GroupBy, SelectMany, navigations, non-entity projections,
        // multiple-collection updates) is not skipped there — each runs and asserts its actual failure
        // mode (translation failure or cross-DbSet rejection), tagged with a // Fails: <reason> comment.
        typeof(JsonQueryTestBase<>),
        typeof(Microsoft.EntityFrameworkCore.ModelBuilding.ModelBuilderTest.ComplexTypeTestBase),
        typeof(Microsoft.EntityFrameworkCore.ModelBuilding.ModelBuilderTest.InheritanceTestBase),
        typeof(Microsoft.EntityFrameworkCore.ModelBuilding.ModelBuilderTest.ManyToManyTestBase),
        typeof(Microsoft.EntityFrameworkCore.ModelBuilding.ModelBuilderTest.ManyToOneTestBase),
        typeof(Microsoft.EntityFrameworkCore.ModelBuilding.ModelBuilderTest.ModelBuilderTestBase),
        typeof(Microsoft.EntityFrameworkCore.ModelBuilding.ModelBuilderTest.NonRelationshipTestBase),
        typeof(Microsoft.EntityFrameworkCore.ModelBuilding.ModelBuilderTest.OneToManyTestBase),
        typeof(Microsoft.EntityFrameworkCore.ModelBuilding.ModelBuilderTest.OneToOneTestBase),
        typeof(Microsoft.EntityFrameworkCore.ModelBuilding.ModelBuilderTest.OwnedTypesTestBase),
        typeof(Microsoft.EntityFrameworkCore.Scaffolding.CompiledModelTestBase),
        typeof(Microsoft.EntityFrameworkCore.Update.UpdatesTestBase<>),
#endif

#if EF9
        // Test bases that existed only in EF9.
        // Bulk ExecuteUpdate/ExecuteDelete ARE supported (EF9+), but only for single-collection,
        // Where-scoped queries with scalar setters. This complex-type conformance suite targets
        // scenarios outside that supported subset, so it remains ignored here; behavioral coverage
        // lives in FunctionalTests/Query/ExecuteDeleteTests.cs and ExecuteUpdateTests.cs.
        typeof(Microsoft.EntityFrameworkCore.BulkUpdates.ComplexTypeBulkUpdatesTestBase<>),
#endif

#if !EF8 && !EF9
        // Test bases added in EF10+.
#if !EF11
        typeof(AdHocJsonQueryTestBase),
#endif
        // NorthwindFunctionsQueryMongoTest exists only for EF8 and EF9 — the EF10 build deliberately omits it.
        typeof(NorthwindFunctionsQueryTestBase<>),
        typeof(Microsoft.EntityFrameworkCore.ModelBuilding.ModelBuilderTest.ComplexCollectionTestBase),
        typeof(Microsoft.EntityFrameworkCore.Query.Associations.AssociationsBulkUpdateTestBase<>),
        typeof(Microsoft.EntityFrameworkCore.Query.Associations.AssociationsCollectionTestBase<>),
        typeof(Microsoft.EntityFrameworkCore.Query.Associations.AssociationsMiscellaneousTestBase<>),
        typeof(Microsoft.EntityFrameworkCore.Query.Associations.AssociationsPrimitiveCollectionTestBase<>),
        typeof(Microsoft.EntityFrameworkCore.Query.Associations.AssociationsProjectionTestBase<>),
        typeof(Microsoft.EntityFrameworkCore.Query.Associations.AssociationsSetOperationsTestBase<>),
        typeof(Microsoft.EntityFrameworkCore.Query.Associations.AssociationsStructuralEqualityTestBase<>),
        typeof(Microsoft.EntityFrameworkCore.Query.Associations.ComplexProperties.ComplexPropertiesBulkUpdateTestBase<>),
        typeof(Microsoft.EntityFrameworkCore.Query.Associations.ComplexProperties.ComplexPropertiesCollectionTestBase<>),
        typeof(Microsoft.EntityFrameworkCore.Query.Associations.ComplexProperties.ComplexPropertiesMiscellaneousTestBase<>),
        typeof(Microsoft.EntityFrameworkCore.Query.Associations.ComplexProperties.ComplexPropertiesPrimitiveCollectionTestBase<>),
        typeof(Microsoft.EntityFrameworkCore.Query.Associations.ComplexProperties.ComplexPropertiesProjectionTestBase<>),
        typeof(Microsoft.EntityFrameworkCore.Query.Associations.ComplexProperties.ComplexPropertiesSetOperationsTestBase<>),
        typeof(Microsoft.EntityFrameworkCore.Query.Associations.ComplexProperties.ComplexPropertiesStructuralEqualityTestBase<>),
        typeof(Microsoft.EntityFrameworkCore.Query.Associations.Navigations.NavigationsCollectionTestBase<>),
        typeof(Microsoft.EntityFrameworkCore.Query.Associations.Navigations.NavigationsIncludeTestBase<>),
        typeof(Microsoft.EntityFrameworkCore.Query.Associations.Navigations.NavigationsMiscellaneousTestBase<>),
        typeof(Microsoft.EntityFrameworkCore.Query.Associations.Navigations.NavigationsPrimitiveCollectionTestBase<>),
        typeof(Microsoft.EntityFrameworkCore.Query.Associations.Navigations.NavigationsProjectionTestBase<>),
        typeof(Microsoft.EntityFrameworkCore.Query.Associations.Navigations.NavigationsSetOperationsTestBase<>),
        typeof(Microsoft.EntityFrameworkCore.Query.Associations.Navigations.NavigationsStructuralEqualityTestBase<>),
        typeof(Microsoft.EntityFrameworkCore.Query.Associations.OwnedNavigations.OwnedNavigationsCollectionTestBase<>),
        typeof(Microsoft.EntityFrameworkCore.Query.Associations.OwnedNavigations.OwnedNavigationsMiscellaneousTestBase<>),
        typeof(Microsoft.EntityFrameworkCore.Query.Associations.OwnedNavigations.OwnedNavigationsPrimitiveCollectionTestBase<>),
        typeof(Microsoft.EntityFrameworkCore.Query.Associations.OwnedNavigations.OwnedNavigationsProjectionTestBase<>),
        typeof(Microsoft.EntityFrameworkCore.Query.Associations.OwnedNavigations.OwnedNavigationsSetOperationsTestBase<>),
        typeof(Microsoft.EntityFrameworkCore.Query.Associations.OwnedNavigations.OwnedNavigationsStructuralEqualityTestBase<>),
        typeof(Microsoft.EntityFrameworkCore.Query.Translations.ByteArrayTranslationsTestBase<>),
        typeof(Microsoft.EntityFrameworkCore.Query.Translations.EnumTranslationsTestBase<>),
        typeof(Microsoft.EntityFrameworkCore.Query.Translations.GuidTranslationsTestBase<>),
        typeof(Microsoft.EntityFrameworkCore.Query.Translations.MathTranslationsTestBase<>),
        typeof(Microsoft.EntityFrameworkCore.Query.Translations.MiscellaneousTranslationsTestBase<>),
        typeof(Microsoft.EntityFrameworkCore.Query.Translations.Operators.ArithmeticOperatorTranslationsTestBase<>),
        typeof(Microsoft.EntityFrameworkCore.Query.Translations.Operators.BitwiseOperatorTranslationsTestBase<>),
        typeof(Microsoft.EntityFrameworkCore.Query.Translations.Operators.ComparisonOperatorTranslationsTestBase<>),
        typeof(Microsoft.EntityFrameworkCore.Query.Translations.Operators.LogicalOperatorTranslationsTestBase<>),
        typeof(Microsoft.EntityFrameworkCore.Query.Translations.Operators.MiscellaneousOperatorTranslationsTestBase<>),
        typeof(Microsoft.EntityFrameworkCore.Query.Translations.StringTranslationsTestBase<>),
        typeof(Microsoft.EntityFrameworkCore.Query.Translations.Temporal.DateOnlyTranslationsTestBase<>),
        typeof(Microsoft.EntityFrameworkCore.Query.Translations.Temporal.DateTimeOffsetTranslationsTestBase<>),
        typeof(Microsoft.EntityFrameworkCore.Query.Translations.Temporal.DateTimeTranslationsTestBase<>),
        typeof(Microsoft.EntityFrameworkCore.Query.Translations.Temporal.TimeOnlyTranslationsTestBase<>),
        typeof(Microsoft.EntityFrameworkCore.Query.Translations.Temporal.TimeSpanTranslationsTestBase<>),
        typeof(Microsoft.EntityFrameworkCore.Types.TypeTestBase<,>),
#endif
    ];

    protected override Assembly TargetAssembly
        => typeof(MongoComplianceTest).Assembly;
}
