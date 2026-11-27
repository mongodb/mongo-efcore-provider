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

using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.TestModels.Northwind;
using Microsoft.EntityFrameworkCore.TestUtilities;
using MongoDB.Driver;
using MongoDB.Driver.Linq;
using MongoDB.EntityFrameworkCore.Query.NativeTranslation;
using MongoDB.EntityFrameworkCore.FunctionalTests.Utilities;
#if !EF11
using Xunit.Abstractions;
#endif
using Xunit.Sdk;

namespace MongoDB.EntityFrameworkCore.SpecificationTests.Query;

public class NorthwindMiscellaneousQueryMongoTest
    : NorthwindMiscellaneousQueryTestBase<NorthwindQueryMongoFixture<NoopModelCustomizer>>
{
    public NorthwindMiscellaneousQueryMongoTest(
        NorthwindQueryMongoFixture<NoopModelCustomizer> fixture,
        ITestOutputHelper testOutputHelper)
        : base(fixture)
    {
        ClearLog();
    }

    [ConditionalFact]
    public virtual void Check_all_tests_overridden()
        => TestHelpers.AssertAllMethodsOverridden(GetType());

#if EF8 || EF9
    public override async Task DefaultIfEmpty_over_empty_collection_followed_by_projecting_constant(bool async)
    {
        // Fails: Subquery selection EF-X001
        await AssertTranslationFailed(() => base.DefaultIfEmpty_over_empty_collection_followed_by_projecting_constant(async));
    }

    public override async Task DefaultIfEmpty_without_group_join(bool async)
    {
        // Fails: Subquery selection EF-X001
        await AssertTranslationFailed(() => base.DefaultIfEmpty_without_group_join(async));
    }

#else
    public override async Task DefaultIfEmpty_top_level(bool async)
    {
        // Fails: Subquery selection EF-X001
        await AssertTranslationFailed(() => base.DefaultIfEmpty_top_level(async));
    }

    public override async Task DefaultIfEmpty_without_group_join(bool async)
    {
        // Fails: Subquery selection EF-X001
        await AssertTranslationFailed(() => base.DefaultIfEmpty_without_group_join(async));
    }

    public override async Task DefaultIfEmpty_over_empty_collection_followed_by_projecting_constant(bool async)
    {
        // Fails: Navigations issue EF-216
        await AssertTranslationFailed(() => base.DefaultIfEmpty_over_empty_collection_followed_by_projecting_constant(async));
    }

    public override async Task Coalesce_Correct_TypeMapping_Double(bool async)
    {
        await base.Coalesce_Correct_TypeMapping_Double(async);

        AssertMql();
    }

    public override async Task Coalesce_Correct_Multiple_Same_TypeMapping(bool async)
    {
        await base.Coalesce_Correct_Multiple_Same_TypeMapping(async);

#if EF11
        AssertMql(
            """
            Employees.{ "$sort" : { "_id" : 1 } }, { "$match" : { "$expr" : { "$ne" : [{ "$ifNull" : [{ "$add" : [{ "$toLong" : "$ReportsTo" }, 1] }, { "$ifNull" : [{ "$add" : [{ "$toLong" : "$ReportsTo" }, 2] }, { "$add" : [{ "$toLong" : "$ReportsTo" }, 3] }] }] }, null] } } }, { "$project" : { "_v" : { "$ifNull" : [{ "$add" : ["$ReportsTo", 1] }, { "$ifNull" : [{ "$add" : ["$ReportsTo", 2] }, { "$add" : ["$ReportsTo", 3] }] }] }, "_id" : 0 } }
            """);
#else
        AssertMql(
            """
            Employees.{ "$sort" : { "_id" : 1 } }, { "$project" : { "_v" : { "$ifNull" : [{ "$add" : ["$ReportsTo", 1] }, { "$ifNull" : [{ "$add" : ["$ReportsTo", 2] }, { "$add" : ["$ReportsTo", 3] }] }] }, "_id" : 0 } }
            """);
#endif
    }

    public override async Task DefaultIfEmpty_top_level_followed_by_constant_Select(bool async)
    {
        // Fails: Subquery selection EF-X001
        await AssertTranslationFailed(() => base.DefaultIfEmpty_top_level_followed_by_constant_Select(async));

        AssertMql(
        );
    }

    public override async Task DefaultIfEmpty_top_level_preceded_by_constant_Select(bool async)
    {
        // Fails: Subquery selection EF-X001
        await AssertTranslationFailed(() => base.DefaultIfEmpty_top_level_preceded_by_constant_Select(async));

        AssertMql(
        );
    }

    public override async Task SelectMany_correlated_with_Select_value_type_and_DefaultIfEmpty_in_selector(bool async)
    {
        // Fails: Subquery selection EF-X001
        await AssertTranslationFailed(() =>
            base.SelectMany_correlated_with_Select_value_type_and_DefaultIfEmpty_in_selector(async));

        AssertMql(
        );
    }

    public override async Task Late_subquery_pushdown(bool async)
    {
        // Fails: Subquery selection EF-X001
        await AssertTranslationFailed(() => base.Late_subquery_pushdown(async));

        if (MongoSpecTestHelpers.IsNativeOnly)
        {
            AssertMql();
        }
        else
        {
            AssertMql("Orders."
            );
        }
    }

    public override async Task Where_nanosecond_and_microsecond_component(bool async)
    {
        // Fails: Sub-second DateTime component translation EF-X015
        await AssertTranslationFailed(() => base.Where_nanosecond_and_microsecond_component(async));

        if (MongoSpecTestHelpers.IsNativeOnly)
        {
            AssertMql();
        }
        else
        {
            AssertMql("Orders."
            );
        }
    }

    public override async Task Coalesce_Correct_TypeMapping_String(bool async)
    {
        await base.Coalesce_Correct_TypeMapping_String(async);

        AssertMql(
            """
            Customers.{ "$sort" : { "_id" : 1 } }, { "$project" : { "_v" : { "$ifNull" : ["$Region", { "$literal" : "no region specified" }] }, "_id" : 0 } }
            """);
    }

    public override async Task Any_on_distinct(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertNoMultiCollectionQuerySupport(() => base.Any_on_distinct(async));
    }

    public override async Task Contains_on_distinct(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertNoMultiCollectionQuerySupport(() => base.Contains_on_distinct(async));
    }

    public override async Task All_on_distinct(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertNoMultiCollectionQuerySupport(() => base.All_on_distinct(async));
    }

    public override async Task SelectMany_correlated_with_DefaultIfEmpty_and_Select_value_type_in_selector_throws(bool async)
    {
        await base.SelectMany_correlated_with_DefaultIfEmpty_and_Select_value_type_in_selector_throws(async);

        AssertMql();
    }

    public override async Task Select_Order(bool async)
    {
        await base.Select_Order(async);

        AssertMql(
            """
            Customers.{ "$sort" : { "_id" : 1 } }, { "$project" : { "_id" : "$_id" } }
            """);
    }

    public override async Task Select_OrderDescending(bool async)
    {
        await base.Select_OrderDescending(async);

        AssertMql(
            """
            Customers.{ "$sort" : { "_id" : -1 } }, { "$project" : { "_id" : "$_id" } }
            """);
    }

    public override async Task Where_Order_First(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertNoMultiCollectionQuerySupport(() => base.Where_Order_First(async));
    }

    public override async Task IQueryable_captured_variable()
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertNoMultiCollectionQuerySupport(() => base.IQueryable_captured_variable());
    }

    public override async Task Skip_1_Take_0_works_when_constant(bool async)
    {
        // Fails: Subqueries not supported EF-X001
        await AssertTranslationFailed(() => base.Skip_1_Take_0_works_when_constant(async));

        AssertMql();
    }

    public override async Task Take_0_works_when_constant(bool async)
    {
        // Fails: Subqueries not supported EF-X001
        await AssertTranslationFailed(() => base.Take_0_works_when_constant(async));

        AssertMql();
    }

    public override async Task Compiler_generated_local_closure_produces_valid_parameter_name(bool async)
    {
        await base.Compiler_generated_local_closure_produces_valid_parameter_name(async);

        AssertMql(
            """
            Customers.{ "$match" : { "_id" : { "$eq" : "ALFKI" }, "City" : { "$eq" : "Berlin" } } }
            """);
    }

    public override async Task Static_member_access_gets_parameterized_within_larger_evaluatable(bool async)
    {
        await base.Static_member_access_gets_parameterized_within_larger_evaluatable(async);

        AssertMql(
            """
            Customers.{ "$match" : { "_id" : { "$eq" : "ALFKI" } } }
            """);
    }

    public override async Task Ternary_Not_Null_Contains(bool async)
    {
        await base.Ternary_Not_Null_Contains(async);

        AssertMql(
            """
            Orders.{ "$sort" : { "_id" : 1 } }, { "$match" : { "$expr" : { "$regexMatch" : { "input" : { "$cond" : { "if" : { "$ne" : ["$$ROOT", null] }, "then" : { "$concat" : [{ "$ifNull" : [{ "$toString" : "$_id" }, ""] }, { "$literal" : "" }] }, "else" : { "$literal" : null } } }, "regex" : { "$regularExpression" : { "pattern" : "1", "options" : "s" } } } } } }, { "$limit" : 1 }, { "$project" : { "_v" : { "$cond" : { "if" : { "$ne" : ["$$ROOT", null] }, "then" : { "$concat" : [{ "$ifNull" : [{ "$toString" : "$_id" }, ""] }, { "$literal" : "" }] }, "else" : { "$literal" : null } } }, "_id" : 0 } }
            """);
    }

    public override async Task Ternary_Not_Null_endsWith_Non_Numeric_First_Part(bool async)
    {
        await base.Ternary_Not_Null_endsWith_Non_Numeric_First_Part(async);

        AssertMql(
            """
            Orders.{ "$sort" : { "_id" : 1 } }, { "$match" : { "$expr" : { "$regexMatch" : { "input" : { "$cond" : { "if" : { "$ne" : ["$$ROOT", null] }, "then" : { "$concat" : [{ "$literal" : "" }, { "$ifNull" : [{ "$toString" : "$_id" }, ""] }, { "$literal" : "" }] }, "else" : { "$literal" : null } } }, "regex" : { "$regularExpression" : { "pattern" : "1\\z", "options" : "s" } } } } } }, { "$limit" : 1 }, { "$project" : { "_v" : { "$cond" : { "if" : { "$ne" : ["$$ROOT", null] }, "then" : { "$concat" : [{ "$literal" : "" }, { "$ifNull" : [{ "$toString" : "$_id" }, ""] }, { "$literal" : "" }] }, "else" : { "$literal" : null } } }, "_id" : 0 } }
            """);
    }

    public override async Task Ternary_Null_Equals_Non_Numeric_First_Part(bool async)
    {
        await base.Ternary_Null_Equals_Non_Numeric_First_Part(async);

        AssertMql(
            """
            Orders.{ "$sort" : { "_id" : 1 } }, { "$match" : { "$expr" : { "$eq" : [{ "$cond" : { "if" : { "$eq" : ["$$ROOT", null] }, "then" : { "$literal" : null }, "else" : { "$concat" : [{ "$literal" : "" }, { "$ifNull" : [{ "$toString" : "$_id" }, ""] }, { "$literal" : "" }] } } }, { "$literal" : "1" }] } } }, { "$limit" : 1 }, { "$project" : { "_v" : { "$cond" : { "if" : { "$eq" : ["$$ROOT", null] }, "then" : { "$literal" : null }, "else" : { "$concat" : [{ "$literal" : "" }, { "$ifNull" : [{ "$toString" : "$_id" }, ""] }, { "$literal" : "" }] } } }, "_id" : 0 } }
            """);
    }

    public override async Task Ternary_Null_StartsWith(bool async)
    {
        await base.Ternary_Null_StartsWith(async);

        AssertMql(
            """
            Orders.{ "$sort" : { "_id" : 1 } }, { "$match" : { "$expr" : { "$regexMatch" : { "input" : { "$cond" : { "if" : { "$eq" : ["$$ROOT", null] }, "then" : { "$literal" : null }, "else" : { "$concat" : [{ "$ifNull" : [{ "$toString" : "$_id" }, ""] }, { "$literal" : "" }] } } }, "regex" : { "$regularExpression" : { "pattern" : "^1", "options" : "s" } } } } } }, { "$limit" : 1 }, { "$project" : { "_v" : { "$cond" : { "if" : { "$eq" : ["$$ROOT", null] }, "then" : { "$literal" : null }, "else" : { "$concat" : [{ "$ifNull" : [{ "$toString" : "$_id" }, ""] }, { "$literal" : "" }] } } }, "_id" : 0 } }
            """);
    }

    public override async Task Column_access_inside_subquery_predicate(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertNoMultiCollectionQuerySupport(() => base.Column_access_inside_subquery_predicate(async));
    }

    public override async Task Cast_to_object_over_parameter_directly_in_lambda(bool async)
    {
        await base.Cast_to_object_over_parameter_directly_in_lambda(async);

        AssertMql(
            """
            Orders.{ "$set" : { "__sort0" : { "$literal" : 8 } } }, { "$sort" : { "__sort0" : 1 } }, { "$unset" : ["__sort0"] }
            """);
    }

#endif

    public override async Task Subquery_DefaultIfEmpty_Any(bool async)
    {
        // Fails: No subquery support EF-X001
        await AssertTranslationFailed(() => base.Subquery_DefaultIfEmpty_Any(async));
    }

    public override async Task Shaper_command_caching_when_parameter_names_different(bool async)
    {
        await base.Shaper_command_caching_when_parameter_names_different(async);

        AssertMql(
            """
            Customers.{ "$match" : { "_id" : { "$eq" : "ALFKI" } } }, { "$count" : "v" }
            """,
            //
            """
            Customers.{ "$match" : { "_id" : { "$eq" : "ALFKI" } } }, { "$count" : "v" }
            """);
    }

    public override async Task Can_convert_manually_build_expression_with_default(bool async)
    {
        await base.Can_convert_manually_build_expression_with_default(async);

        AssertMql(
            """
            Customers.{ "$match" : { "City" : { "$ne" : null } } }, { "$count" : "v" }
            """,
            //
            """
            Customers.{ "$match" : { "City" : { "$ne" : null } } }, { "$count" : "v" }
            """);
    }

    public override async Task Lifting_when_subquery_nested_order_by_anonymous(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.Lifting_when_subquery_nested_order_by_anonymous(async));

        AssertMql(
        );
    }

    public override async Task Lifting_when_subquery_nested_order_by_simple(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.Lifting_when_subquery_nested_order_by_simple(async));

        AssertMql(
        );
    }

    public override async Task Local_dictionary(bool async)
    {
        await base.Local_dictionary(async);

        AssertMql(
            """
            Customers.{ "$match" : { "_id" : { "$eq" : "ALFKI" } } }, { "$limit" : 2 }
            """);
    }

    public override async Task Entity_equality_self(bool async)
    {
        await base.Entity_equality_self(async);

        AssertMql(
            """
            Customers.{ "$match" : { "$expr" : { "$eq" : ["$$ROOT", "$$ROOT"] } } }, { "$project" : { "_id" : "$_id" } }
            """);
    }

    public override async Task Entity_equality_local(bool async)
    {
        await base.Entity_equality_local(async);

        AssertMql(
            """
            Customers.{ "$match" : { "_id" : { "$eq" : "ANATR" } } }, { "$project" : { "_id" : "$_id" } }
            """);
    }

    public override async Task Entity_equality_local_composite_key(bool async)
    {
        await base.Entity_equality_local_composite_key(async);

        AssertMql(
            """
            OrderDetails.{ "$match" : { "_id.OrderID" : { "$eq" : 10248 }, "_id.ProductID" : { "$eq" : 11 } } }
            """);
    }

    public override async Task Entity_equality_local_double_check(bool async)
    {
        await base.Entity_equality_local_double_check(async);

        AssertMql(
            """
            Customers.{ "$match" : { "$and" : [{ "_id" : { "$eq" : "ANATR" } }, { "_id" : { "$eq" : "ANATR" } }] } }, { "$project" : { "_id" : "$_id" } }
            """);
    }

    public override async Task Join_with_entity_equality_local_on_both_sources(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() =>
            base.Join_with_entity_equality_local_on_both_sources(async));

        if (MongoSpecTestHelpers.IsNativeOnly)
        {
            AssertMql();
        }
        else
        {
            AssertMql(
                """
                Customers.
                """);
        }
    }

    public override async Task Entity_equality_local_inline(bool async)
    {
        await base.Entity_equality_local_inline(async);

        AssertMql(
            """
            Customers.{ "$match" : { "_id" : { "$eq" : "ANATR" } } }, { "$project" : { "_id" : "$_id" } }
            """);
    }

    public override async Task Entity_equality_local_inline_composite_key(bool async)
    {
        await base.Entity_equality_local_inline_composite_key(async);

        AssertMql(
            """
            OrderDetails.{ "$match" : { "_id.OrderID" : { "$eq" : 10248 }, "_id.ProductID" : { "$eq" : 11 } } }
            """);
    }

    public override async Task Entity_equality_null(bool async)
    {
        await base.Entity_equality_null(async);

        AssertMql(
            """
            Customers.{ "$match" : { "$expr" : { "$eq" : ["$$ROOT", null] } } }, { "$project" : { "_id" : "$_id" } }
            """);
    }

    public override async Task Entity_equality_null_composite_key(bool async)
    {
        await base.Entity_equality_null_composite_key(async);

        AssertMql(
            """
            OrderDetails.{ "$match" : { "$expr" : { "$eq" : ["$$ROOT", null] } } }
            """);
    }

    public override async Task Entity_equality_not_null(bool async)
    {
        await base.Entity_equality_not_null(async);

        AssertMql(
            """
            Customers.{ "$match" : { "$expr" : { "$ne" : ["$$ROOT", null] } } }, { "$project" : { "_id" : "$_id" } }
            """);
    }

    public override async Task Entity_equality_not_null_composite_key(bool async)
    {
        await base.Entity_equality_not_null_composite_key(async);

        AssertMql(
            """
            OrderDetails.{ "$match" : { "$expr" : { "$ne" : ["$$ROOT", null] } } }
            """);
    }

    public override async Task Entity_equality_through_nested_anonymous_type_projection(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.DTO_subquery_orderby(async));

        AssertMql(
        );
    }

    public override async Task Entity_equality_through_DTO_projection(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.DTO_subquery_orderby(async));

        AssertMql(
        );
    }

    public override async Task Entity_equality_through_subquery(bool async)
    {
        await AssertNoMultiCollectionQuerySupport(() => base.Entity_equality_through_subquery(async));
    }

    public override async Task Entity_equality_through_include(bool async)
    {
        await base.Entity_equality_through_include(async);

        AssertMql(
            """
            Customers.{ "$match" : { "$expr" : { "$eq" : ["$$ROOT", null] } } }, { "$project" : { "_id" : "$_id" } }
            """);
    }

    public override async Task Entity_equality_orderby(bool async)
    {
        await base.Entity_equality_orderby(async);

        AssertMql(
            """
            Customers.{ "$sort" : { "_id" : 1 } }
            """);
    }

    public override async Task Entity_equality_orderby_descending_composite_key(bool async)
    {
        await base.Entity_equality_orderby_descending_composite_key(async);

        AssertMql(
            """
            OrderDetails.{ "$sort" : { "_id.OrderID" : -1, "_id.ProductID" : -1 } }
            """);
    }

    public override async Task Entity_equality_orderby_subquery(bool async)
    {
        await AssertNoMultiCollectionQuerySupport(() => base.Entity_equality_orderby_subquery(async));
    }

    public override async Task Entity_equality_orderby_descending_subquery_composite_key(bool async)
    {
        await AssertNoMultiCollectionQuerySupport(() => base.Entity_equality_orderby_descending_subquery_composite_key(async));
    }

#if EF8 || EF9
    public override async Task Default_if_empty_top_level(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.Default_if_empty_top_level(async));

        AssertMql(
        );
    }

    public override async Task Join_with_default_if_empty_on_both_sources(bool async)
    {
        // Fails: Join shape not translated EF-X017
        await AssertTranslationFailed(() => base.Join_with_default_if_empty_on_both_sources(async));
    }

    public override async Task Default_if_empty_top_level_followed_by_projecting_constant(bool async)
    {
        // Fails: Subquery selection EF-X001
        await AssertTranslationFailed(() => base.Default_if_empty_top_level_followed_by_projecting_constant(async));
    }

    public override async Task Default_if_empty_top_level_positive(bool async)
    {
        // Fails: Subquery selection EF-X001
        await AssertTranslationFailed(() => base.Default_if_empty_top_level_positive(async));
    }

    public override async Task Default_if_empty_top_level_projection(bool async)
    {
        // Fails: Subquery selection EF-X001
        await AssertTranslationFailed(() => base.Default_if_empty_top_level_projection(async));
    }

#else
    public override async Task Join_with_DefaultIfEmpty_on_both_sources(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.Join_with_DefaultIfEmpty_on_both_sources(async));

        AssertMql(
        );
    }

    public override async Task DefaultIfEmpty_top_level_positive(bool async)
    {
        // Fails: Navigations issue EF-216
        await AssertTranslationFailed(() => base.DefaultIfEmpty_top_level_positive(async));
    }

    public override async Task DefaultIfEmpty_top_level_projection(bool async)
    {
        // Fails: Navigations issue EF-216
        await AssertTranslationFailed(() => base.DefaultIfEmpty_top_level_projection(async));
    }

#endif

    public override async Task Where_query_composition(bool async)
    {
        // Fails: Navigations issue EF-216
        await AssertTranslationFailed(() =>
            base.Where_query_composition(async));

        if (MongoSpecTestHelpers.IsNativeOnly)
        {
            AssertMql();
        }
        else
        {
            AssertMql(
                """
                        Employees.
                        """);
        }
    }

    public override async Task Where_query_composition_is_null(bool async)
    {
        // Fails: Navigations issue EF-216
        await AssertTranslationFailed(() =>
            base.Where_query_composition_is_null(async));

        if (MongoSpecTestHelpers.IsNativeOnly)
        {
            AssertMql();
        }
        else
        {
            AssertMql(
                """
                        Employees.
                        """);
        }
    }

    public override async Task Where_query_composition_is_not_null(bool async)
    {
        // Fails: Navigations issue EF-216
        await AssertTranslationFailed(() =>
            base.Where_query_composition_is_not_null(async));

        if (MongoSpecTestHelpers.IsNativeOnly)
        {
            AssertMql();
        }
        else
        {
            AssertMql(
                """
                        Employees.
                        """);
        }
    }

    public override async Task Where_query_composition_entity_equality_one_element_SingleOrDefault(bool async)
    {
        // Fails: Navigations issue EF-216
        await AssertTranslationFailed(() =>
            base.Where_query_composition_entity_equality_one_element_SingleOrDefault(async));

        if (MongoSpecTestHelpers.IsNativeOnly)
        {
            AssertMql();
        }
        else
        {
            AssertMql(
                """
                        Employees.
                        """);
        }
    }

    public override async Task Where_query_composition_entity_equality_one_element_Single(bool async)
    {
        // Fails: Navigations issue EF-216
        await AssertTranslationFailed(() =>
            base.Where_query_composition_entity_equality_one_element_Single(async));

        if (MongoSpecTestHelpers.IsNativeOnly)
        {
            AssertMql();
        }
        else
        {
            AssertMql(
                """
                        Employees.
                        """);
        }
    }

    public override async Task Where_query_composition_entity_equality_one_element_FirstOrDefault(bool async)
    {
        // Fails: Navigations issue EF-216
        await AssertTranslationFailed(() =>
            base.Where_query_composition_entity_equality_one_element_FirstOrDefault(async));

        if (MongoSpecTestHelpers.IsNativeOnly)
        {
            AssertMql();
        }
        else
        {
            AssertMql(
                """
                        Employees.
                        """);
        }
    }

    public override async Task Where_query_composition_entity_equality_one_element_First(bool async)
    {
        // Fails: Navigations issue EF-216
        await AssertTranslationFailed(() =>
            base.Where_query_composition_entity_equality_one_element_First(async));

        if (MongoSpecTestHelpers.IsNativeOnly)
        {
            AssertMql();
        }
        else
        {
            AssertMql(
                """
                        Employees.
                        """);
        }
    }

    public override async Task Where_query_composition_entity_equality_no_elements_SingleOrDefault(bool async)
    {
        // Fails: Navigations issue EF-216
        await AssertTranslationFailed(() =>
            base.Where_query_composition_entity_equality_no_elements_SingleOrDefault(async));

        if (MongoSpecTestHelpers.IsNativeOnly)
        {
            AssertMql();
        }
        else
        {
            AssertMql(
                """
                        Employees.
                        """);
        }
    }

    public override async Task Where_query_composition_entity_equality_no_elements_Single(bool async)
    {
        // Fails: Navigations issue EF-216
        await AssertTranslationFailed(() =>
            base.Where_query_composition_entity_equality_no_elements_Single(async));

        if (MongoSpecTestHelpers.IsNativeOnly)
        {
            AssertMql();
        }
        else
        {
            AssertMql(
                """
                        Employees.
                        """);
        }
    }

    public override async Task Where_query_composition_entity_equality_no_elements_FirstOrDefault(bool async)
    {
        // Fails: Navigations issue EF-216
        await AssertTranslationFailed(() =>
            base.Where_query_composition_entity_equality_no_elements_FirstOrDefault(async));

        if (MongoSpecTestHelpers.IsNativeOnly)
        {
            AssertMql();
        }
        else
        {
            AssertMql(
                """
                        Employees.
                        """);
        }
    }

    public override async Task Where_query_composition_entity_equality_no_elements_First(bool async)
    {
        // Fails: Navigations issue EF-216
        await AssertTranslationFailed(() =>
            base.Where_query_composition_entity_equality_no_elements_First(async));

        if (MongoSpecTestHelpers.IsNativeOnly)
        {
            AssertMql();
        }
        else
        {
            AssertMql(
                """
                        Employees.
                        """);
        }
    }

    public override async Task Where_query_composition_entity_equality_multiple_elements_SingleOrDefault(bool async)
    {
        // Fails: Navigations issue EF-216
        await AssertTranslationFailed(() =>
            base.Where_query_composition_entity_equality_multiple_elements_SingleOrDefault(async));

        if (MongoSpecTestHelpers.IsNativeOnly)
        {
            AssertMql();
        }
        else
        {
            AssertMql(
                """
                        Employees.
                        """);
        }
    }

    public override async Task Where_query_composition_entity_equality_multiple_elements_Single(bool async)
    {
        // Fails: Navigations issue EF-216
        await AssertTranslationFailed(() =>
            base.Where_query_composition_entity_equality_multiple_elements_Single(async));

        if (MongoSpecTestHelpers.IsNativeOnly)
        {
            AssertMql();
        }
        else
        {
            AssertMql(
                """
                        Employees.
                        """);
        }
    }

    public override async Task Where_query_composition_entity_equality_multiple_elements_FirstOrDefault(bool async)
    {
        // Fails: Navigations issue EF-216
        await AssertTranslationFailed(() =>
            base.Where_query_composition_entity_equality_multiple_elements_FirstOrDefault(async));

        if (MongoSpecTestHelpers.IsNativeOnly)
        {
            AssertMql();
        }
        else
        {
            AssertMql(
                """
                        Employees.
                        """);
        }
    }

    public override async Task Where_query_composition_entity_equality_multiple_elements_First(bool async)
    {
        // Fails: Navigations issue EF-216
        await AssertTranslationFailed(() =>
            base.Where_query_composition_entity_equality_multiple_elements_First(async));

        if (MongoSpecTestHelpers.IsNativeOnly)
        {
            AssertMql();
        }
        else
        {
            AssertMql(
                """
                        Employees.
                        """);
        }
    }

    public override async Task Where_query_composition2(bool async)
    {
        // Fails: Navigations issue EF-216
        await AssertTranslationFailed(() =>
            base.Where_query_composition2(async));

        if (MongoSpecTestHelpers.IsNativeOnly)
        {
            AssertMql();
        }
        else
        {
            AssertMql(
                """
                        Employees.
                        """);
        }
    }

    public override async Task Where_query_composition2_FirstOrDefault(bool async)
    {
        // Fails: Navigations issue EF-216
        await AssertTranslationFailed(() =>
            base.Where_query_composition2_FirstOrDefault(async));

        if (MongoSpecTestHelpers.IsNativeOnly)
        {
            AssertMql();
        }
        else
        {
            AssertMql(
                """
                        Employees.
                        """);
        }
    }

    public override async Task Where_query_composition2_FirstOrDefault_with_anonymous(bool async)
    {
        // Fails: Navigations issue EF-216
        await AssertTranslationFailed(() =>
            base.Where_query_composition2_FirstOrDefault_with_anonymous(async));

        if (MongoSpecTestHelpers.IsNativeOnly)
        {
            AssertMql();
        }
        else
        {
            AssertMql(
                """
                        Employees.
                        """);
        }
    }

    public override async Task Select_Subquery_Single(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.DTO_subquery_orderby(async));

        AssertMql(
        );
    }

    public override async Task Select_Where_Subquery_Deep_Single(bool async)
    {
        await AssertNoMultiCollectionQuerySupport(() => base.Select_Where_Subquery_Deep_Single(async));
    }

    public override async Task Select_Where_Subquery_Deep_First(bool async)
    {
        await AssertNoMultiCollectionQuerySupport(() => base.Select_Where_Subquery_Deep_First(async));
    }

    public override async Task Select_Where_Subquery_Equality(bool async)
    {
        await AssertNoMultiCollectionQuerySupport(() => base.Select_Where_Subquery_Equality(async));
    }

    public override async Task Where_subquery_anon(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.Where_subquery_anon(async));

        AssertMql(
        );
    }

    public override async Task Where_subquery_anon_nested(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.Where_subquery_anon_nested(async));

        AssertMql(
        );
    }

    public override async Task OrderBy_SelectMany(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.OrderBy_SelectMany(async));

        AssertMql(
        );
    }

    public override async Task Let_any_subquery_anonymous(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.Let_any_subquery_anonymous(async));

        AssertMql(
        );
    }

    public override async Task OrderBy_arithmetic(bool async)
    {
        await base.OrderBy_arithmetic(async);

        AssertMql(
            """
            Employees.{ "$set" : { "__sort0" : { "$subtract" : ["$_id", "$_id"] } } }, { "$sort" : { "__sort0" : 1 } }, { "$unset" : ["__sort0"] }
            """);
    }

    public override async Task OrderBy_condition_comparison(bool async)
    {
        await base.OrderBy_condition_comparison(async);

        AssertMql(
            """
            Products.{ "$set" : { "__sort0" : { "$gt" : ["$UnitsInStock", 0] } } }, { "$sort" : { "__sort0" : 1, "_id" : 1 } }, { "$unset" : ["__sort0"] }
            """);
    }

    public override async Task OrderBy_ternary_conditions(bool async)
    {
        await base.OrderBy_ternary_conditions(async);

        AssertMql(
            """
            Products.{ "$set" : { "__sort0" : { "$cond" : { "if" : { "$gt" : ["$UnitsInStock", 10] }, "then" : { "$gt" : ["$_id", 40] }, "else" : { "$lte" : ["$_id", 40] } } } } }, { "$sort" : { "__sort0" : 1, "_id" : 1 } }, { "$unset" : ["__sort0"] }
            """);
    }

    public override async Task OrderBy_any(bool async)
    {
        // The aggregate or quantifier over the navigation collection reads a `$lookup` array; the base test checks the rows.
        await base.OrderBy_any(async);

        AssertMql(
            """
            Customers.{ "$lookup" : { "from" : "Orders", "localField" : "_id", "foreignField" : "CustomerID", "as" : "_lookup_Orders" } }, { "$set" : { "__sort0" : { "$gte" : [{ "$size" : { "$filter" : { "input" : { "$ifNull" : ["$_lookup_Orders", []] }, "as" : "e", "cond" : { "$gt" : ["$$e._id", 11000] } } } }, 1] } } }, { "$sort" : { "__sort0" : 1, "_id" : 1 } }, { "$unset" : ["__sort0"] }
            """);
    }

    public override async Task Skip(bool async)
    {
        await base.Skip(async);

        AssertMql(
            """
            Customers.{ "$sort" : { "_id" : 1 } }, { "$skip" : 5 }
            """);
    }

    public override async Task Skip_no_orderby(bool async)
    {
        await base.Skip_no_orderby(async);

        AssertMql(
            """
            Customers.{ "$skip" : 5 }
            """);
    }

    public override async Task Skip_orderby_const(bool async)
    {
        await base.Skip_orderby_const(async);

        AssertMql(
            """
            Customers.{ "$set" : { "__sort0" : { "$literal" : true } } }, { "$sort" : { "__sort0" : 1 } }, { "$unset" : ["__sort0"] }, { "$skip" : 5 }
            """);
    }

    public override async Task Skip_Take(bool async)
    {
        await base.Skip_Take(async);

        AssertMql(
            """
            Customers.{ "$sort" : { "ContactName" : 1 } }, { "$skip" : 5 }, { "$limit" : 10 }
            """);
    }

    public override async Task Join_Customers_Orders_Skip_Take(bool async)
    {
        await base.Join_Customers_Orders_Skip_Take(async);
        AssertMql(
            """
            Customers.{ "$lookup" : { "from" : "Orders", "localField" : "_id", "foreignField" : "CustomerID", "as" : "_lookup_Orders" } }, { "$unwind" : { "path" : "$_lookup_Orders", "preserveNullAndEmptyArrays" : false } }, { "$sort" : { "_lookup_Orders._id" : 1 } }, { "$skip" : 10 }, { "$limit" : 5 }, { "$project" : { "ContactName" : "$ContactName", "OrderID" : "$_lookup_Orders._id", "_id" : 0 } }
            """);
    }

    public override async Task Join_Customers_Orders_Skip_Take_followed_by_constant_projection(bool async)
    {
        await base.Join_Customers_Orders_Skip_Take_followed_by_constant_projection(async);
        AssertMql(
            """
            Customers.{ "$lookup" : { "from" : "Orders", "localField" : "_id", "foreignField" : "CustomerID", "as" : "_lookup_Orders" } }, { "$unwind" : { "path" : "$_lookup_Orders", "preserveNullAndEmptyArrays" : false } }, { "$sort" : { "_lookup_Orders._id" : 1 } }, { "$skip" : 10 }, { "$limit" : 5 }, { "$project" : { "_v" : { "$literal" : "Foo" }, "_id" : 0 } }
            """);
    }

    public override async Task Join_Customers_Orders_Projection_With_String_Concat_Skip_Take(bool async)
    {
        await base.Join_Customers_Orders_Projection_With_String_Concat_Skip_Take(async);
        AssertMql(
            """
            Customers.{ "$lookup" : { "from" : "Orders", "localField" : "_id", "foreignField" : "CustomerID", "as" : "_lookup_Orders" } }, { "$unwind" : { "path" : "$_lookup_Orders", "preserveNullAndEmptyArrays" : false } }, { "$sort" : { "_lookup_Orders._id" : 1 } }, { "$skip" : 10 }, { "$limit" : 5 }, { "$project" : { "Contact" : { "$concat" : [{ "$ifNull" : ["$ContactName", ""] }, { "$literal" : " " }, { "$ifNull" : ["$ContactTitle", ""] }] }, "OrderID" : "$_lookup_Orders._id", "_id" : 0 } }
            """);
    }

    public override async Task Join_Customers_Orders_Orders_Skip_Take_Same_Properties(bool async)
    {
        await base.Join_Customers_Orders_Orders_Skip_Take_Same_Properties(async);
        AssertMql(
            """
            Orders.{ "$lookup" : { "from" : "Customers", "localField" : "CustomerID", "foreignField" : "_id", "as" : "_lookup_Customer_1" } }, { "$match" : { "_lookup_Customer_1.0" : { "$exists" : true } } }, { "$set" : { "_lookup_Customer_1" : { "$arrayElemAt" : ["$_lookup_Customer_1", 0] } } }, { "$lookup" : { "from" : "Customers", "localField" : "CustomerID", "foreignField" : "_id", "as" : "_lookup_Customer" } }, { "$match" : { "_lookup_Customer.0" : { "$exists" : true } } }, { "$set" : { "_lookup_Customer" : { "$arrayElemAt" : ["$_lookup_Customer", 0] } } }, { "$sort" : { "_id" : 1 } }, { "$skip" : 10 }, { "$limit" : 5 }, { "$project" : { "OrderID" : "$_id", "CustomerIDA" : "$_lookup_Customer._id", "CustomerIDB" : "$_lookup_Customer_1._id", "ContactNameA" : "$_lookup_Customer.ContactName", "ContactNameB" : "$_lookup_Customer_1.ContactName", "_id" : 0 } }
            """);
    }

    public override async Task Ternary_should_not_evaluate_both_sides(bool async)
    {
        await base.Ternary_should_not_evaluate_both_sides(async);

        AssertMql(
            """
            Customers.{ "$project" : { "CustomerID" : "$_id", "Data1" : { "$literal" : "none" }, "Data2" : { "$literal" : "none" }, "Data3" : { "$literal" : "none" }, "_id" : 0 } }
            """);
    }

    public override async Task Ternary_should_not_evaluate_both_sides_with_parameter(bool async)
    {
        await base.Ternary_should_not_evaluate_both_sides_with_parameter(async);

        AssertMql(
            """
            Orders.{ "$project" : { "Data1" : { "$literal" : true }, "Data2" : { "$literal" : true }, "_id" : 0 } }
            """);
    }

    public override async Task Take_Skip(bool async)
    {
        await base.Take_Skip(async);

        AssertMql(
            """
            Customers.{ "$sort" : { "ContactName" : 1 } }, { "$limit" : 10 }, { "$skip" : 5 }
            """);
    }

    public override async Task Take_Skip_Distinct(bool async)
    {
        await base.Take_Skip_Distinct(async);

        AssertMql(
            """
            Customers.{ "$sort" : { "ContactName" : 1 } }, { "$limit" : 10 }, { "$skip" : 5 }, { "$group" : { "_id" : "$$ROOT" } }, { "$replaceRoot" : { "newRoot" : "$_id" } }
            """);
    }

    public override async Task Take_Skip_Distinct_Caching(bool async)
    {
        await base.Take_Skip_Distinct_Caching(async);

        AssertMql(
            """
            Customers.{ "$sort" : { "ContactName" : 1 } }, { "$limit" : 10 }, { "$skip" : 5 }, { "$group" : { "_id" : "$$ROOT" } }, { "$replaceRoot" : { "newRoot" : "$_id" } }
            """,
            //
            """
            Customers.{ "$sort" : { "ContactName" : 1 } }, { "$limit" : 15 }, { "$skip" : 10 }, { "$group" : { "_id" : "$$ROOT" } }, { "$replaceRoot" : { "newRoot" : "$_id" } }
            """);
    }

    public override async Task Take_Distinct_Count(bool async)
    {
        await base.Take_Distinct_Count(async);

        AssertMql(
            """
            Orders.{ "$limit" : 5 }, { "$group" : { "_id" : "$$ROOT" } }, { "$replaceRoot" : { "newRoot" : "$_id" } }, { "$count" : "v" }
            """);
    }

    public override async Task Take_Where_Distinct_Count(bool async)
    {
        await base.Take_Where_Distinct_Count(async);

        AssertMql(
            """
            Orders.{ "$match" : { "CustomerID" : { "$eq" : "FRANK" } } }, { "$limit" : 5 }, { "$group" : { "_id" : "$$ROOT" } }, { "$replaceRoot" : { "newRoot" : "$_id" } }, { "$count" : "v" }
            """);
    }

    public override async Task Queryable_simple(bool async)
    {
        await base.Queryable_simple(async);

        AssertMql(
            """
            Customers.
            """);
    }

    public override async Task Queryable_simple_anonymous(bool async)
    {
        await base.Queryable_simple_anonymous(async);

        AssertMql(
            """
            Customers.{ "$project" : { "c" : "$$ROOT", "_id" : 0 } }
            """);
    }

    public override async Task Queryable_nested_simple(bool async)
    {
        await base.Queryable_nested_simple(async);

        AssertMql(
            """
            Customers.
            """);
    }

    public override async Task Queryable_simple_anonymous_projection_subquery(bool async)
    {
        await base.Queryable_simple_anonymous_projection_subquery(async);

        AssertMql(
            """
            Customers.{ "$limit" : 91 }, { "$project" : { "City" : "$City", "_id" : 0 } }
            """);
    }

    public override async Task Queryable_simple_anonymous_subquery(bool async)
    {
        await base.Queryable_simple_anonymous_subquery(async);

        AssertMql(
            """
            Customers.{ "$limit" : 91 }
            """);
    }

    public override async Task Take_simple(bool async)
    {
        await base.Take_simple(async);

        AssertMql(
            """
            Customers.{ "$sort" : { "_id" : 1 } }, { "$limit" : 10 }
            """);
    }

    public override async Task Take_simple_parameterized(bool async)
    {
        await base.Take_simple_parameterized(async);

        AssertMql(
            """
            Customers.{ "$sort" : { "_id" : 1 } }, { "$limit" : 10 }
            """);
    }

    public override async Task Take_simple_projection(bool async)
    {
        await base.Take_simple_projection(async);

        AssertMql(
            """
            Customers.{ "$sort" : { "_id" : 1 } }, { "$limit" : 10 }, { "$project" : { "City" : "$City", "_id" : 0 } }
            """);
    }

    public override async Task Take_subquery_projection(bool async)
    {
        await base.Take_subquery_projection(async);

        AssertMql(
            """
            Customers.{ "$sort" : { "_id" : 1 } }, { "$limit" : 2 }, { "$project" : { "City" : "$City", "_id" : 0 } }
            """);
    }

    public override async Task OrderBy_Take_Count(bool async)
    {
        await base.OrderBy_Take_Count(async);

        AssertMql(
            """
            Orders.{ "$sort" : { "_id" : 1 } }, { "$limit" : 5 }, { "$count" : "v" }
            """);
    }

    public override async Task Take_OrderBy_Count(bool async)
    {
        await base.Take_OrderBy_Count(async);

        AssertMql(
            """
            Orders.{ "$limit" : 5 }, { "$sort" : { "_id" : 1 } }, { "$count" : "v" }
            """);
    }

    public override async Task Any_simple(bool async)
    {
        await base.Any_simple(async);

        AssertMql(
            """
            Customers.{ "$limit" : 1 }
            """);
    }

    public override async Task Any_predicate(bool async)
    {
        await base.Any_predicate(async);

        AssertMql(
            """
            Customers.{ "$match" : { "ContactName" : { "$regularExpression" : { "pattern" : "^A", "options" : "s" } } } }, { "$limit" : 1 }
            """);
    }

    public override async Task Any_nested_negated(bool async)
    {
        await AssertNoMultiCollectionQuerySupport(() => base.Any_nested_negated(async));
    }

    public override async Task Any_nested_negated2(bool async)
    {
        await AssertNoMultiCollectionQuerySupport(() => base.Any_nested_negated2(async));
    }

    public override async Task Any_nested_negated3(bool async)
    {
        await AssertNoMultiCollectionQuerySupport(() => base.Any_nested_negated3(async));
    }

    public override async Task Any_nested(bool async)
    {
        await AssertNoMultiCollectionQuerySupport(() => base.Any_nested(async));
    }

    public override async Task Any_nested2(bool async)
    {
        await AssertNoMultiCollectionQuerySupport(() => base.Any_nested2(async));
    }

    public override async Task Any_nested3(bool async)
    {
        await AssertNoMultiCollectionQuerySupport(() => base.Any_nested3(async));
    }

    public override async Task Any_with_multiple_conditions_still_uses_exists(bool async)
    {
        // The aggregate or quantifier over the navigation collection reads a `$lookup` array; the base test checks the rows.
        await base.Any_with_multiple_conditions_still_uses_exists(async);

        AssertMql(
            """
            Customers.{ "$lookup" : { "from" : "Orders", "localField" : "_id", "foreignField" : "CustomerID", "as" : "_lookup_Orders" } }, { "$match" : { "City" : { "$eq" : "London" }, "_lookup_Orders" : { "$elemMatch" : { "EmployeeID" : { "$eq" : 1 } } } } }
            """);
    }

#if EF9
    public override async Task Any_on_distinct(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertNoMultiCollectionQuerySupport(() => base.Any_on_distinct(async));
    }

    public override async Task Contains_on_distinct(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertNoMultiCollectionQuerySupport(() => base.Contains_on_distinct(async));
    }

    public override async Task All_on_distinct(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertNoMultiCollectionQuerySupport(() => base.All_on_distinct(async));
    }

#endif

    public override async Task All_top_level(bool async)
    {
        await base.All_top_level(async);

        AssertMql(
            """
            Customers.{ "$match" : { "ContactName" : { "$not" : { "$regularExpression" : { "pattern" : "^A", "options" : "s" } } } } }, { "$limit" : 1 }
            """);
    }

    public override async Task All_top_level_column(bool async)
    {
        await base.All_top_level_column(async);

        AssertMql(
            """
            Customers.{ "$match" : { "$expr" : { "$not" : [{ "$eq" : [{ "$indexOfCP" : ["$ContactName", "$ContactName"] }, 0] }] } } }, { "$limit" : 1 }
            """);
    }

    public override async Task All_top_level_subquery(bool async)
    {
        // Fails: Subqueries not supported EF-X001
        await AssertTranslationFailed(() =>
            base.All_top_level_subquery(async));

        if (MongoSpecTestHelpers.IsNativeOnly)
        {
            AssertMql();
        }
        else
        {
            AssertMql(
                """
                        Customers.
                        """);
        }
    }

    public override async Task All_top_level_subquery_ef_property(bool async)
    {
        // Fails: Subqueries not supported EF-X001
        await AssertTranslationFailed(() =>
            base.All_top_level_subquery_ef_property(async));

        if (MongoSpecTestHelpers.IsNativeOnly)
        {
            AssertMql();
        }
        else
        {
            AssertMql(
                """
                        Customers.
                        """);
        }
    }

    public override async Task Where_select_many_or(bool async)
    {
        // Fails: Subquery selection EF-X001
        await AssertTranslationFailed(() => base.Where_select_many_or(async));
    }

    public override async Task Where_select_many_or2(bool async)
    {
        // Fails: Subquery selection EF-X001
        await AssertTranslationFailed(() => base.Where_select_many_or2(async));
    }

    public override async Task Where_select_many_or3(bool async)
    {
        // Fails: Subquery selection EF-X001
        await AssertTranslationFailed(() => base.Where_select_many_or3(async));
    }

    public override async Task Where_select_many_or4(bool async)
    {
        // Fails: Subquery selection EF-X001
        await AssertTranslationFailed(() => base.Where_select_many_or4(async));
    }

    public override async Task Where_select_many_or_with_parameter(bool async)
    {
        // Fails: Subquery selection EF-X001
        await AssertTranslationFailed(() => base.Where_select_many_or_with_parameter(async));
    }

    public override async Task SelectMany_simple_subquery(bool async)
    {
        // Fails: Subquery selection EF-X001
        await AssertTranslationFailed(() => base.SelectMany_simple_subquery(async));
    }

    public override async Task SelectMany_simple1(bool async)
    {
        // Fails: Subquery selection EF-X001
        await AssertTranslationFailed(() => base.SelectMany_simple1(async));
    }

    public override async Task SelectMany_simple2(bool async)
    {
        // Fails: Subquery selection EF-X001
        await AssertTranslationFailed(() => base.SelectMany_simple2(async));
    }

    public override async Task SelectMany_entity_deep(bool async)
    {
        // Fails: Subquery selection EF-X001
        await AssertTranslationFailed(() => base.SelectMany_entity_deep(async));
    }

    public override async Task SelectMany_projection1(bool async)
    {
        // Fails: Subquery selection EF-X001
        await AssertTranslationFailed(() => base.SelectMany_projection1(async));
    }

    public override async Task SelectMany_projection2(bool async)
    {
        // Fails: Subquery selection EF-X001
        await AssertTranslationFailed(() => base.SelectMany_projection2(async));
    }

    public override async Task SelectMany_Count(bool async)
    {
        // Fails: Subquery selection EF-X001
        await AssertTranslationFailed(() => base.SelectMany_Count(async));
    }

    public override async Task SelectMany_LongCount(bool async)
    {
        // Fails: Subquery selection EF-X001
        await AssertTranslationFailed(() => base.SelectMany_LongCount(async));
    }

    public override async Task SelectMany_OrderBy_ThenBy_Any(bool async)
    {
        // Fails: Subquery selection EF-X001
        await AssertTranslationFailed(() => base.SelectMany_OrderBy_ThenBy_Any(async));
    }

    public override async Task Join_Where_Count(bool async)
    {
        await base.Join_Where_Count(async);
        AssertMql(
            """
            Customers.{ "$match" : { "_id" : { "$eq" : "ALFKI" } } }, { "$lookup" : { "from" : "Orders", "localField" : "_id", "foreignField" : "CustomerID", "as" : "_lookup_Orders" } }, { "$unwind" : { "path" : "$_lookup_Orders", "preserveNullAndEmptyArrays" : false } }, { "$count" : "v" }
            """);
    }

    public override async Task Where_Join_Any(bool async)
    {
        // The aggregate or quantifier over the navigation collection reads a `$lookup` array; the base test checks the rows.
        await base.Where_Join_Any(async);

        AssertMql(
            """
            Customers.{ "$lookup" : { "from" : "Orders", "localField" : "_id", "foreignField" : "CustomerID", "as" : "_lookup_Orders" } }, { "$match" : { "_id" : { "$regularExpression" : { "pattern" : "^A", "options" : "s" } }, "_lookup_Orders" : { "$elemMatch" : { "OrderDate" : { "$eq" : { "$date" : "1998-01-15T00:00:00Z" } } } } } }
            """);
    }

    public override async Task Where_Join_Exists(bool async)
    {
#if EF11
        await base.Where_Join_Exists(async);

        AssertMql(
            """
            Customers.{ "$lookup" : { "from" : "Orders", "localField" : "_id", "foreignField" : "CustomerID", "as" : "_lookup_Orders" } }, { "$match" : { "_id" : { "$eq" : "ALFKI" }, "_lookup_Orders" : { "$elemMatch" : { "OrderDate" : { "$eq" : { "$date" : "2008-10-23T23:00:00Z" } } } } } }
            """);
#else
        // Fails: Not throwing expected translation failed exception from EF, but still throws EF-X002
        await AssertNoMultiCollectionQuerySupport(() => AssertQuery(
            async,
            ss => ss.Set<Customer>().Where(c =>
                c.CustomerID == "ALFKI" && c.Orders.Exists(o => o.OrderDate == new DateTime(2008, 10, 24)))));
#endif
    }

    public override async Task Where_Join_Exists_Inequality(bool async)
    {
#if EF11
        await base.Where_Join_Exists_Inequality(async);

        AssertMql(
            """
            Customers.{ "$lookup" : { "from" : "Orders", "localField" : "_id", "foreignField" : "CustomerID", "as" : "_lookup_Orders" } }, { "$match" : { "_id" : { "$eq" : "ALFKI" }, "_lookup_Orders" : { "$elemMatch" : { "OrderDate" : { "$ne" : { "$date" : "2008-10-23T23:00:00Z" } } } } } }
            """);
#else
        // Fails: Not throwing expected translation failed exception from EF, but still throws EF-X002
        await AssertNoMultiCollectionQuerySupport(() => AssertQuery(
            async,
            ss => ss.Set<Customer>().Where(c =>
                c.CustomerID == "ALFKI" && c.Orders.Exists(o => o.OrderDate != new DateTime(2008, 10, 24)))));
#endif
    }

    public override async Task Where_Join_Exists_Constant(bool async)
    {
#if EF11
        await base.Where_Join_Exists_Constant(async);

        AssertMql(
            """
            Customers.{ "$lookup" : { "from" : "Orders", "localField" : "_id", "foreignField" : "CustomerID", "as" : "_lookup_Orders" } }, { "$match" : { "_id" : { "$eq" : "ALFKI" }, "_lookup_Orders" : { "$elemMatch" : { "_id" : { "$type" : -1 } } } } }
            """);
#else
        // Fails: Not throwing expected translation failed exception from EF, but still throws EF-X002
        await AssertNoMultiCollectionQuerySupport(() => AssertQuery(
            async,
            ss => ss.Set<Customer>().Where(c => c.CustomerID == "ALFKI" && c.Orders.Exists(o => false))));

        AssertMql();
#endif
    }

    public override async Task Where_Join_Not_Exists(bool async)
    {
#if EF11
        await base.Where_Join_Not_Exists(async);

        AssertMql(
            """
            Customers.{ "$lookup" : { "from" : "Orders", "localField" : "_id", "foreignField" : "CustomerID", "as" : "_lookup_Orders" } }, { "$match" : { "_id" : { "$eq" : "ALFKI" }, "_lookup_Orders" : { "$not" : { "$elemMatch" : { "_id" : { "$type" : -1 } } } } } }
            """);
#else
        // Fails: Not throwing expected translation failed exception from EF, but still throws EF-X002
        await AssertNoMultiCollectionQuerySupport(() => AssertQuery(
            async,
            ss => ss.Set<Customer>().Where(c => c.CustomerID == "ALFKI" && !c.Orders.Exists(o => false))));

        AssertMql();
#endif
    }

    public override async Task Join_OrderBy_Count(bool async)
    {
        await base.Join_OrderBy_Count(async);
        AssertMql(
            """
            Customers.{ "$set" : { "__sort0" : "$_id" } }, { "$sort" : { "__sort0" : 1 } }, { "$unset" : ["__sort0"] }, { "$lookup" : { "from" : "Orders", "localField" : "_id", "foreignField" : "CustomerID", "as" : "_lookup_Orders" } }, { "$unwind" : { "path" : "$_lookup_Orders", "preserveNullAndEmptyArrays" : false } }, { "$count" : "v" }
            """);
    }

    public override async Task Multiple_joins_Where_Order_Any(bool async)
    {
        await base.Multiple_joins_Where_Order_Any(async);
        AssertMql(
            """
            Customers.{ "$match" : { "City" : { "$eq" : "London" } } }, { "$sort" : { "_id" : 1 } }, { "$lookup" : { "from" : "Orders", "localField" : "_id", "foreignField" : "CustomerID", "as" : "_lookup_Orders" } }, { "$unwind" : { "path" : "$_lookup_Orders", "preserveNullAndEmptyArrays" : false } }, { "$lookup" : { "from" : "OrderDetails", "localField" : "_lookup_Orders._id", "foreignField" : "_id.OrderID", "as" : "_lookup_OrderDetails" } }, { "$unwind" : { "path" : "$_lookup_OrderDetails", "preserveNullAndEmptyArrays" : false } }, { "$limit" : 1 }
            """);
    }

    public override async Task Where_join_select(bool async)
    {
        await base.Where_join_select(async);
        AssertMql(
            """
            Customers.{ "$match" : { "_id" : { "$eq" : "ALFKI" } } }, { "$lookup" : { "from" : "Orders", "localField" : "_id", "foreignField" : "CustomerID", "as" : "_lookup_Orders" } }, { "$unwind" : { "path" : "$_lookup_Orders", "preserveNullAndEmptyArrays" : false } }
            """);
    }

    public override async Task Where_orderby_join_select(bool async)
    {
        await base.Where_orderby_join_select(async);
        AssertMql(
            """
            Customers.{ "$match" : { "_id" : { "$ne" : "ALFKI" } } }, { "$sort" : { "_id" : 1 } }, { "$lookup" : { "from" : "Orders", "localField" : "_id", "foreignField" : "CustomerID", "as" : "_lookup_Orders" } }, { "$unwind" : { "path" : "$_lookup_Orders", "preserveNullAndEmptyArrays" : false } }
            """);
    }

    public override async Task Where_join_orderby_join_select(bool async)
    {
        await base.Where_join_orderby_join_select(async);

        AssertMql(
            """
            Customers.{ "$match" : { "_id" : { "$ne" : "ALFKI" } } }, { "$set" : { "__sort0" : "$_id" } }, { "$sort" : { "__sort0" : 1 } }, { "$unset" : ["__sort0"] }, { "$lookup" : { "from" : "Orders", "localField" : "_id", "foreignField" : "CustomerID", "as" : "_lookup_Orders" } }, { "$unwind" : { "path" : "$_lookup_Orders", "preserveNullAndEmptyArrays" : false } }, { "$lookup" : { "from" : "OrderDetails", "localField" : "_lookup_Orders._id", "foreignField" : "_id.OrderID", "as" : "_lookup_OrderDetails" } }, { "$unwind" : { "path" : "$_lookup_OrderDetails", "preserveNullAndEmptyArrays" : false } }
            """);
    }

    public override async Task Where_select_many(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.Where_select_many(async));

        AssertMql(
        );
    }

    public override async Task Where_orderby_select_many(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.Where_orderby_select_many(async));

        AssertMql(
        );
    }

    public override async Task SelectMany_cartesian_product_with_ordering(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.DTO_subquery_orderby(async));

        AssertMql(
        );
    }

    public override async Task SelectMany_Joined_DefaultIfEmpty(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.DTO_subquery_orderby(async));

        AssertMql(
        );
    }

    public override async Task SelectMany_Joined_DefaultIfEmpty2(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.DTO_subquery_orderby(async));

        AssertMql(
        );
    }

    public override async Task SelectMany_Joined_DefaultIfEmpty3(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.DTO_subquery_orderby(async));

        AssertMql(
        );
    }

    public override async Task SelectMany_Joined_Take(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.DTO_subquery_orderby(async));

        AssertMql(
        );
    }

    public override async Task Take_with_single(bool async)
    {
        await base.Take_with_single(async);

        AssertMql(
            """
            Customers.{ "$sort" : { "_id" : 1 } }, { "$limit" : 1 }, { "$limit" : 2 }
            """);
    }

    public override async Task Take_with_single_select_many(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.Take_with_single_select_many(async));

        AssertMql(
        );
    }

    public override async Task Distinct_Skip(bool async)
    {
        await base.Distinct_Skip(async);

        AssertMql(
            """
            Customers.{ "$group" : { "_id" : "$$ROOT" } }, { "$replaceRoot" : { "newRoot" : "$_id" } }, { "$sort" : { "_id" : 1 } }, { "$skip" : 5 }
            """);
    }

    public override async Task Distinct_Skip_Take(bool async)
    {
        await base.Distinct_Skip_Take(async);

        AssertMql(
            """
            Customers.{ "$group" : { "_id" : "$$ROOT" } }, { "$replaceRoot" : { "newRoot" : "$_id" } }, { "$sort" : { "ContactName" : 1 } }, { "$skip" : 5 }, { "$limit" : 10 }
            """);
    }

    public override async Task Skip_Distinct(bool async)
    {
        await base.Skip_Distinct(async);

        AssertMql(
            """
            Customers.{ "$sort" : { "ContactName" : 1 } }, { "$skip" : 5 }, { "$group" : { "_id" : "$$ROOT" } }, { "$replaceRoot" : { "newRoot" : "$_id" } }
            """);
    }

    public override async Task Skip_Take_Distinct(bool async)
    {
        await base.Skip_Take_Distinct(async);

        AssertMql(
            """
            Customers.{ "$sort" : { "ContactName" : 1 } }, { "$skip" : 5 }, { "$limit" : 10 }, { "$group" : { "_id" : "$$ROOT" } }, { "$replaceRoot" : { "newRoot" : "$_id" } }
            """);
    }

    public override async Task Skip_Take_Any(bool async)
    {
        await base.Skip_Take_Any(async);

        AssertMql(
            """
            Customers.{ "$sort" : { "ContactName" : 1 } }, { "$skip" : 5 }, { "$limit" : 10 }, { "$limit" : 1 }
            """);
    }

    public override async Task Skip_Take_All(bool async)
    {
        await base.Skip_Take_All(async);

        AssertMql(
            """
            Customers.{ "$sort" : { "_id" : 1 } }, { "$skip" : 4 }, { "$limit" : 7 }, { "$match" : { "_id" : { "$not" : { "$regularExpression" : { "pattern" : "^B", "options" : "s" } } } } }, { "$limit" : 1 }
            """);
    }

    public override async Task Take_All(bool async)
    {
        await base.Take_All(async);

        AssertMql(
            """
            Customers.{ "$sort" : { "_id" : 1 } }, { "$limit" : 4 }, { "$match" : { "_id" : { "$not" : { "$regularExpression" : { "pattern" : "^A", "options" : "s" } } } } }, { "$limit" : 1 }
            """);
    }

    public override async Task Skip_Take_Any_with_predicate(bool async)
    {
        await base.Skip_Take_Any_with_predicate(async);

        AssertMql(
            """
            Customers.{ "$sort" : { "_id" : 1 } }, { "$skip" : 5 }, { "$limit" : 7 }, { "$match" : { "_id" : { "$regularExpression" : { "pattern" : "^C", "options" : "s" } } } }, { "$limit" : 1 }
            """);
    }

    public override async Task Take_Any_with_predicate(bool async)
    {
        await base.Take_Any_with_predicate(async);

        AssertMql(
            """
            Customers.{ "$sort" : { "_id" : 1 } }, { "$limit" : 5 }, { "$match" : { "_id" : { "$regularExpression" : { "pattern" : "^B", "options" : "s" } } } }, { "$limit" : 1 }
            """);
    }

    public override async Task OrderBy(bool async)
    {
        await base.OrderBy(async);

        AssertMql(
            """
            Customers.{ "$sort" : { "_id" : 1 } }
            """);
    }

    public override async Task OrderBy_true(bool async)
    {
        await base.OrderBy_true(async);

        AssertMql(
            """
            Customers.{ "$set" : { "__sort0" : { "$literal" : true } } }, { "$sort" : { "__sort0" : 1 } }, { "$unset" : ["__sort0"] }
            """);
    }

    public override async Task OrderBy_integer(bool async)
    {
        await base.OrderBy_integer(async);

        AssertMql(
            """
            Customers.{ "$set" : { "__sort0" : { "$literal" : 3 } } }, { "$sort" : { "__sort0" : 1 } }, { "$unset" : ["__sort0"] }
            """);
    }

    public override async Task OrderBy_parameter(bool async)
    {
        await base.OrderBy_parameter(async);

        AssertMql(
            """
            Customers.{ "$set" : { "__sort0" : { "$literal" : 5 } } }, { "$sort" : { "__sort0" : 1 } }, { "$unset" : ["__sort0"] }
            """);
    }

    public override async Task OrderBy_anon(bool async)
    {
        await base.OrderBy_anon(async);

        AssertMql(
            """
            Customers.{ "$sort" : { "_id" : 1 } }, { "$project" : { "CustomerID" : "$_id", "_id" : 0 } }
            """);
    }

    public override async Task OrderBy_anon2(bool async)
    {
        await base.OrderBy_anon2(async);

        AssertMql(
            """
            Customers.{ "$sort" : { "_id" : 1 } }, { "$project" : { "c" : "$$ROOT", "_id" : 0 } }
            """);
    }

    public override async Task Distinct_Take(bool async)
    {
        await base.Distinct_Take(async);

        AssertMql(
            """
            Orders.{ "$group" : { "_id" : "$$ROOT" } }, { "$replaceRoot" : { "newRoot" : "$_id" } }, { "$sort" : { "_id" : 1 } }, { "$limit" : 5 }
            """);
    }

    public override async Task Distinct_Take_Count(bool async)
    {
        await base.Distinct_Take_Count(async);

        AssertMql(
            """
            Orders.{ "$group" : { "_id" : "$$ROOT" } }, { "$replaceRoot" : { "newRoot" : "$_id" } }, { "$limit" : 5 }, { "$count" : "v" }
            """);
    }

    public override async Task OrderBy_shadow(bool async)
    {
        await base.OrderBy_shadow(async);

        AssertMql(
            """
            Employees.{ "$sort" : { "Title" : 1, "_id" : 1 } }
            """);
    }

    public override async Task OrderBy_multiple(bool async)
    {
        await base.OrderBy_multiple(async);

        AssertMql(
            """
            Customers.{ "$match" : { "_id" : { "$regularExpression" : { "pattern" : "^A", "options" : "s" } } } }, { "$sort" : { "Country" : 1, "City" : 1 } }, { "$project" : { "City" : "$City", "_id" : 0 } }
            """);
    }

    public override async Task OrderBy_ThenBy_Any(bool async)
    {
        await base.OrderBy_ThenBy_Any(async);

        AssertMql(
            """
            Customers.{ "$sort" : { "_id" : 1, "ContactName" : 1 } }, { "$limit" : 1 }
            """);
    }

    public override async Task OrderBy_correlated_subquery1(bool async)
    {
        // Fails: Not throwing expected translation failed exception from EF, but still throws EF-X002
        await AssertTranslationFailed(() =>
            base.OrderBy_correlated_subquery1(async));

        if (MongoSpecTestHelpers.IsNativeOnly)
        {
            AssertMql();
        }
        else
        {
            AssertMql(
                """
                        Customers.
                        """);
        }
    }

    public override async Task OrderBy_correlated_subquery2(bool async)
    {
        await AssertNoMultiCollectionQuerySupport(() => base.OrderBy_correlated_subquery2(async));
    }

    public override async Task Where_subquery_recursive_trivial(bool async)
    {
        // Fails: Navigations issue EF-216
        await AssertTranslationFailed(() =>
            base.Where_subquery_recursive_trivial(async));

        if (MongoSpecTestHelpers.IsNativeOnly)
        {
            AssertMql();
        }
        else
        {
            AssertMql(
                """
                        Employees.
                        """);
        }
    }

    public override async Task Select_DTO_distinct_translated_to_server(bool async)
    {
        await base.Select_DTO_distinct_translated_to_server(async);

        AssertMql(
            """
            Orders.{ "$match" : { "_id" : { "$lt" : 10300 } } }, { "$group" : { "_id" : { "_c" : { "$literal" : true } } } }, { "$project" : { "_c" : "$_id._c", "_id" : 0 } }
            """);
    }

    public override async Task Select_DTO_constructor_distinct_translated_to_server(bool async)
    {
        await base.Select_DTO_constructor_distinct_translated_to_server(async);

        AssertMql(
            """
            Orders.{ "$match" : { "_id" : { "$lt" : 10300 } } }, { "$group" : { "_id" : { "CustomerID" : { "$ifNull" : ["$CustomerID", null] } } } }, { "$project" : { "CustomerID" : "$_id.CustomerID", "_id" : 0 } }
            """);
    }

    public override async Task Select_DTO_constructor_distinct_with_navigation_translated_to_server(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.DTO_subquery_orderby(async));

        AssertMql(
        );
    }

    public override async Task Select_DTO_constructor_distinct_with_collection_projection_translated_to_server(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.DTO_subquery_orderby(async));

        AssertMql(
        );
    }

    public override async Task
        Select_DTO_constructor_distinct_with_collection_projection_translated_to_server_with_binding_after_client_eval(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() =>
            base.Select_DTO_constructor_distinct_with_collection_projection_translated_to_server_with_binding_after_client_eval(
                async));

        AssertMql(
        );
    }

    public override async Task Select_DTO_with_member_init_distinct_translated_to_server(bool async)
    {
        await base.Select_DTO_with_member_init_distinct_translated_to_server(async);

        AssertMql(
            """
            Orders.{ "$match" : { "_id" : { "$lt" : 10300 } } }, { "$group" : { "_id" : { "Id" : { "$ifNull" : ["$CustomerID", null] }, "Count" : "$_id" } } }, { "$project" : { "Id" : "$_id.Id", "Count" : "$_id.Count", "_id" : 0 } }
            """);
    }

    public override async Task Select_nested_collection_count_using_DTO(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.DTO_subquery_orderby(async));

        AssertMql(
        );
    }

    public override async Task Select_DTO_with_member_init_distinct_in_subquery_translated_to_server(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.DTO_subquery_orderby(async));

        AssertMql(
        );
    }

    public override async Task Select_DTO_with_member_init_distinct_in_subquery_translated_to_server_2(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.DTO_subquery_orderby(async));

        AssertMql(
        );
    }

    public override async Task Select_DTO_with_member_init_distinct_in_subquery_used_in_projection_translated_to_server(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.DTO_subquery_orderby(async));

        AssertMql(
        );
    }

    public override async Task Select_correlated_subquery_filtered(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.DTO_subquery_orderby(async));

        AssertMql(
        );
    }

    public override async Task Select_correlated_subquery_ordered(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.DTO_subquery_orderby(async));

        AssertMql(
        );
    }

    public override async Task Where_subquery_on_bool(bool async)
    {
        // Fails: Navigations issue EF-216
        await AssertTranslationFailed(() =>
            base.Where_subquery_on_bool(async));

        if (MongoSpecTestHelpers.IsNativeOnly)
        {
            AssertMql();
        }
        else
        {
            AssertMql(
                """
                        Products.
                        """);
        }
    }

    public override async Task Where_subquery_on_collection(bool async)
    {
        await AssertNoMultiCollectionQuerySupport(() => base.Where_subquery_on_collection(async));
    }

    public override async Task Select_many_cross_join_same_collection(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.Select_many_cross_join_same_collection(async));

        AssertMql(
        );
    }

    public override async Task OrderBy_null_coalesce_operator(bool async)
    {
        await base.OrderBy_null_coalesce_operator(async);

        AssertMql(
            """
            Customers.{ "$set" : { "__sort0" : { "$ifNull" : ["$Region", { "$literal" : "ZZ" }] } } }, { "$sort" : { "__sort0" : 1, "_id" : 1 } }, { "$unset" : ["__sort0"] }
            """);
    }

    public override async Task Select_null_coalesce_operator(bool async)
    {
        await base.Select_null_coalesce_operator(async);

        AssertMql(
            """
            Customers.{ "$set" : { "__sort0" : { "$ifNull" : ["$Region", { "$literal" : "ZZ" }] } } }, { "$sort" : { "__sort0" : 1, "_id" : 1 } }, { "$unset" : ["__sort0"] }, { "$project" : { "CustomerID" : "$_id", "CompanyName" : "$CompanyName", "Region" : { "$ifNull" : ["$Region", { "$literal" : "ZZ" }] }, "_id" : 0 } }
            """);
    }

    // issue #16038
    //            AssertMql(
    //                @"SELECT [c].[CustomerID], [c].[CompanyName], COALESCE([c].[Region], N'ZZ') AS [Region]
    //FROM [Customers] AS [c]
    //ORDER BY [Region], [c].[CustomerID]");
    public override async Task OrderBy_conditional_operator(bool async)
    {
        await base.OrderBy_conditional_operator(async);

        AssertMql(
            """
            Customers.{ "$set" : { "__sort0" : { "$cond" : { "if" : { "$eq" : [{ "$ifNull" : ["$Region", null] }, null] }, "then" : { "$literal" : "ZZ" }, "else" : "$Region" } } } }, { "$sort" : { "__sort0" : 1, "_id" : 1 } }, { "$unset" : ["__sort0"] }
            """);
    }

    public override async Task Null_Coalesce_Short_Circuit(bool async)
    {
        await base.Null_Coalesce_Short_Circuit(async);

        AssertMql(
            """
            Customers.{ "$group" : { "_id" : "$$ROOT" } }, { "$replaceRoot" : { "newRoot" : "$_id" } }, { "$project" : { "Customer" : "$$ROOT", "Test" : { "$literal" : false }, "_id" : 0 } }
            """);
    }

    public override async Task Null_Coalesce_Short_Circuit_with_server_correlated_leftover(bool async)
    {
        await base.Null_Coalesce_Short_Circuit_with_server_correlated_leftover(async);

        AssertMql(
            """
            Customers.{ "$project" : { "Result" : { "$literal" : false }, "_id" : 0 } }
            """);
    }

    public override async Task OrderBy_conditional_operator_where_condition_false(bool async)
    {
        await base.OrderBy_conditional_operator_where_condition_false(async);

        AssertMql(
            """
            Customers.{ "$sort" : { "City" : 1 } }
            """);
    }

    public override async Task OrderBy_comparison_operator(bool async)
    {
        await base.OrderBy_comparison_operator(async);

        AssertMql(
            """
            Customers.{ "$set" : { "__sort0" : { "$eq" : ["$Region", { "$literal" : "ASK" }] } } }, { "$sort" : { "__sort0" : 1 } }, { "$unset" : ["__sort0"] }
            """);
    }

    public override async Task Projection_null_coalesce_operator(bool async)
    {
        await base.Projection_null_coalesce_operator(async);

        AssertMql(
            """
            Customers.{ "$project" : { "CustomerID" : "$_id", "CompanyName" : "$CompanyName", "Region" : { "$ifNull" : ["$Region", { "$literal" : "ZZ" }] }, "_id" : 0 } }
            """);
    }

    public override async Task Filter_coalesce_operator(bool async)
    {
        await base.Filter_coalesce_operator(async);

#if EF8
        AssertMql(
            """
            Customers.{ "$match" : { "$expr" : { "$eq" : [{ "$ifNull" : ["$CompanyName", "$ContactName"] }, { "$literal" : "The Big Cheese" }] } } }
            """);
#else
        AssertMql(
            """
            Customers.{ "$match" : { "$expr" : { "$eq" : [{ "$ifNull" : ["$ContactName", "$CompanyName"] }, { "$literal" : "Liz Nixon" }] } } }
            """);
#endif
    }

    public override async Task Take_skip_null_coalesce_operator(bool async)
    {
        await base.Take_skip_null_coalesce_operator(async);

        AssertMql(
            """
            Customers.{ "$set" : { "__sort0" : { "$ifNull" : ["$Region", { "$literal" : "ZZ" }] } } }, { "$sort" : { "__sort0" : 1 } }, { "$unset" : ["__sort0"] }, { "$limit" : 10 }, { "$skip" : 5 }, { "$group" : { "_id" : "$$ROOT" } }, { "$replaceRoot" : { "newRoot" : "$_id" } }
            """);
    }

    public override async Task Select_take_null_coalesce_operator(bool async)
    {
        await base.Select_take_null_coalesce_operator(async);

        AssertMql(
            """
            Customers.{ "$set" : { "__sort0" : { "$ifNull" : ["$Region", { "$literal" : "ZZ" }] } } }, { "$sort" : { "__sort0" : 1 } }, { "$unset" : ["__sort0"] }, { "$limit" : 5 }, { "$project" : { "CustomerID" : "$_id", "CompanyName" : "$CompanyName", "Region" : { "$ifNull" : ["$Region", { "$literal" : "ZZ" }] }, "_id" : 0 } }
            """);
    }

    // issue #16038
    //            AssertMql(
    //                @"@__p_0='5'
    //SELECT TOP(@__p_0) [c].[CustomerID], [c].[CompanyName], COALESCE([c].[Region], N'ZZ') AS [Region]
    //FROM [Customers] AS [c]
    //ORDER BY [Region]");
    public override async Task Select_take_skip_null_coalesce_operator(bool async)
    {
        await base.Select_take_skip_null_coalesce_operator(async);

        AssertMql(
            """
            Customers.{ "$set" : { "__sort0" : { "$ifNull" : ["$Region", { "$literal" : "ZZ" }] } } }, { "$sort" : { "__sort0" : 1 } }, { "$unset" : ["__sort0"] }, { "$limit" : 10 }, { "$skip" : 5 }, { "$project" : { "CustomerID" : "$_id", "CompanyName" : "$CompanyName", "Region" : { "$ifNull" : ["$Region", { "$literal" : "ZZ" }] }, "_id" : 0 } }
            """);
    }

    public override async Task Select_take_skip_null_coalesce_operator2(bool async)
    {
        await base.Select_take_skip_null_coalesce_operator2(async);

        AssertMql(
            """
            Customers.{ "$set" : { "__sort0" : { "$ifNull" : ["$Region", { "$literal" : "ZZ" }] } } }, { "$sort" : { "__sort0" : 1 } }, { "$unset" : ["__sort0"] }, { "$limit" : 10 }, { "$skip" : 5 }, { "$project" : { "CustomerID" : "$_id", "CompanyName" : "$CompanyName", "Region" : "$Region", "_id" : 0 } }
            """);
    }

    public override async Task Select_take_skip_null_coalesce_operator3(bool async)
    {
        await base.Select_take_skip_null_coalesce_operator3(async);

        AssertMql(
            """
            Customers.{ "$set" : { "__sort0" : { "$ifNull" : ["$Region", { "$literal" : "ZZ" }] } } }, { "$sort" : { "__sort0" : 1 } }, { "$unset" : ["__sort0"] }, { "$limit" : 10 }, { "$skip" : 5 }
            """);
    }

    public override async Task Selected_column_can_coalesce(bool async)
    {
        await base.Selected_column_can_coalesce(async);

        AssertMql(
            """
            Customers.{ "$set" : { "__sort0" : { "$ifNull" : ["$Region", { "$literal" : "ZZ" }] } } }, { "$sort" : { "__sort0" : 1 } }, { "$unset" : ["__sort0"] }
            """);
    }

#if EF8 || EF9
    public override async Task DateTime_parse_is_inlined(bool async)
    {
        await base.DateTime_parse_is_inlined(async);

        AssertMql(
            """
            Orders.{ "$match" : { "OrderDate" : { "$gt" : { "$date" : "1998-01-01T12:00:00Z" } } } }
            """);
    }

    public override async Task DateTime_parse_is_parameterized_when_from_closure(bool async)
    {
        await base.DateTime_parse_is_parameterized_when_from_closure(async);

        AssertMql(
            """
            Orders.{ "$match" : { "OrderDate" : { "$gt" : { "$date" : "1998-01-01T12:00:00Z" } } } }
            """);
    }

    public override async Task New_DateTime_is_inlined(bool async)
    {
        await base.New_DateTime_is_inlined(async);

        AssertMql(
            """
            Orders.{ "$match" : { "OrderDate" : { "$gt" : { "$date" : "1998-01-01T12:00:00Z" } } } }
            """);
    }

    public override async Task New_DateTime_is_parameterized_when_from_closure(bool async)
    {
        await base.New_DateTime_is_parameterized_when_from_closure(async);

        AssertMql(
            """
            Orders.{ "$match" : { "OrderDate" : { "$gt" : { "$date" : "1998-01-01T12:00:00Z" } } } }
            """,
            //
            """
            Orders.{ "$match" : { "OrderDate" : { "$gt" : { "$date" : "1998-01-01T11:00:00Z" } } } }
            """);
    }

#endif

    public override async Task Environment_newline_is_funcletized(bool async)
    {
        await base.Environment_newline_is_funcletized(async);

        // Not asserting baseline since the newline character is different on different platforms.
        //         AssertMql(
        //             """
        // Customers.{ "$match" : { "_id" : { "$regularExpression" : { "pattern" : "\\n", "options" : "s" } } } }
        // """);
    }

    public override async Task Concat_string_int(bool async)
    {
        await base.Concat_string_int(async);

        AssertMql(
            """
            Orders.{ "$project" : { "_v" : { "$concat" : [{ "$ifNull" : [{ "$toString" : "$_id" }, ""] }, { "$ifNull" : ["$CustomerID", ""] }] }, "_id" : 0 } }
            """);
    }

    public override async Task Concat_int_string(bool async)
    {
        await base.Concat_int_string(async);

        AssertMql(
            """
            Orders.{ "$project" : { "_v" : { "$concat" : [{ "$ifNull" : ["$CustomerID", ""] }, { "$ifNull" : [{ "$toString" : "$_id" }, ""] }] }, "_id" : 0 } }
            """);
    }

    public override async Task Concat_parameter_string_int(bool async)
    {
        await base.Concat_parameter_string_int(async);

        AssertMql(
            """
            Orders.{ "$project" : { "_v" : { "$concat" : [{ "$ifNull" : [{ "$literal" : "-" }, ""] }, { "$ifNull" : [{ "$toString" : "$_id" }, ""] }] }, "_id" : 0 } }
            """);
    }

    public override async Task Concat_constant_string_int(bool async)
    {
        await base.Concat_constant_string_int(async);

        AssertMql(
            """
            Orders.{ "$project" : { "_v" : { "$concat" : [{ "$literal" : "-" }, { "$ifNull" : [{ "$toString" : "$_id" }, ""] }] }, "_id" : 0 } }
            """);
    }

    public override async Task String_concat_with_navigation1(bool async)
    {
        await base.String_concat_with_navigation1(async);
        AssertMql(
            """
            Orders.{ "$lookup" : { "from" : "Customers", "localField" : "CustomerID", "foreignField" : "_id", "as" : "_lookup_Customer" } }, { "$set" : { "_lookup_Customer" : { "$arrayElemAt" : ["$_lookup_Customer", 0] } } }, { "$project" : { "_v" : { "$concat" : [{ "$ifNull" : ["$CustomerID", ""] }, { "$literal" : " " }, { "$ifNull" : ["$_lookup_Customer.City", ""] }] }, "_id" : 0 } }
            """);
    }

    public override async Task String_concat_with_navigation2(bool async)
    {
        await base.String_concat_with_navigation2(async);
        AssertMql(
            """
            Orders.{ "$lookup" : { "from" : "Customers", "localField" : "CustomerID", "foreignField" : "_id", "as" : "_lookup_Customer" } }, { "$set" : { "_lookup_Customer" : { "$arrayElemAt" : ["$_lookup_Customer", 0] } } }, { "$project" : { "_v" : { "$concat" : [{ "$ifNull" : ["$_lookup_Customer.City", ""] }, { "$literal" : " " }, { "$ifNull" : ["$_lookup_Customer.City", ""] }] }, "_id" : 0 } }
            """);
    }

#if EF8 || EF9
    public override async Task Select_bitwise_or(bool async)
    {
        await base.Select_bitwise_or(async);

        AssertMql(
            """
            Customers.{ "$sort" : { "_id" : 1 } }, { "$project" : { "CustomerID" : "$_id", "Value" : { "$or" : [{ "$eq" : ["$_id", { "$literal" : "ALFKI" }] }, { "$eq" : ["$_id", { "$literal" : "ANATR" }] }] }, "_id" : 0 } }
            """);
    }

    public override async Task Select_bitwise_or_multiple(bool async)
    {
        await base.Select_bitwise_or_multiple(async);

        AssertMql(
            """
            Customers.{ "$sort" : { "_id" : 1 } }, { "$project" : { "CustomerID" : "$_id", "Value" : { "$or" : [{ "$or" : [{ "$eq" : ["$_id", { "$literal" : "ALFKI" }] }, { "$eq" : ["$_id", { "$literal" : "ANATR" }] }] }, { "$eq" : ["$_id", { "$literal" : "ANTON" }] }] }, "_id" : 0 } }
            """);
    }

    public override async Task Select_bitwise_and(bool async)
    {
        await base.Select_bitwise_and(async);

        AssertMql(
            """
            Customers.{ "$sort" : { "_id" : 1 } }, { "$project" : { "CustomerID" : "$_id", "Value" : { "$and" : [{ "$eq" : ["$_id", { "$literal" : "ALFKI" }] }, { "$eq" : ["$_id", { "$literal" : "ANATR" }] }] }, "_id" : 0 } }
            """);
    }

    public override async Task Select_bitwise_and_or(bool async)
    {
        await base.Select_bitwise_and_or(async);

        AssertMql(
            """
            Customers.{ "$sort" : { "_id" : 1 } }, { "$project" : { "CustomerID" : "$_id", "Value" : { "$or" : [{ "$and" : [{ "$eq" : ["$_id", { "$literal" : "ALFKI" }] }, { "$eq" : ["$_id", { "$literal" : "ANATR" }] }] }, { "$eq" : ["$_id", { "$literal" : "ANTON" }] }] }, "_id" : 0 } }
            """);
    }

    public override async Task Where_bitwise_or_with_logical_or(bool async)
    {
        await base.Where_bitwise_or_with_logical_or(async);

        AssertMql(
            """
            Customers.{ "$match" : { "$or" : [{ "_id" : { "$eq" : "ALFKI" } }, { "_id" : { "$eq" : "ANATR" } }, { "_id" : { "$eq" : "ANTON" } }] } }
            """);
    }

    public override async Task Where_bitwise_and_with_logical_and(bool async)
    {
        await base.Where_bitwise_and_with_logical_and(async);

        AssertMql(
            """
            Customers.{ "$match" : { "$and" : [{ "_id" : { "$eq" : "ALFKI" } }, { "_id" : { "$eq" : "ANATR" } }, { "_id" : { "$eq" : "ANTON" } }] } }
            """);
    }

    public override async Task Where_bitwise_or_with_logical_and(bool async)
    {
        await base.Where_bitwise_or_with_logical_and(async);

        AssertMql(
            """
            Customers.{ "$match" : { "$and" : [{ "$or" : [{ "_id" : { "$eq" : "ALFKI" } }, { "_id" : { "$eq" : "ANATR" } }] }, { "Country" : { "$eq" : "Germany" } }] } }
            """);
    }

    public override async Task Where_bitwise_and_with_logical_or(bool async)
    {
        await base.Where_bitwise_and_with_logical_or(async);

        AssertMql(
            """
            Customers.{ "$match" : { "$or" : [{ "$and" : [{ "_id" : { "$eq" : "ALFKI" } }, { "_id" : { "$eq" : "ANATR" } }] }, { "_id" : { "$eq" : "ANTON" } }] } }
            """);
    }

    public override async Task Where_bitwise_binary_not(bool async)
    {
        if (!TestServer.SupportsBitwiseOperators)
        {
            return;
        }

        await base.Where_bitwise_binary_not(async);

        AssertMql(
            """
            Orders.{ "$match" : { "$expr" : { "$eq" : [{ "$bitNot" : "$_id" }, { "$literal" : -10249 }] } } }
            """);
    }

    public override async Task Where_bitwise_binary_and(bool async)
    {
        // Native renders the integer & as $bitAnd inside $expr (server 6.3+); driver-LINQ answered { $bitsAllSet }.
        if (!TestServer.SupportsBitwiseOperators)
        {
            return;
        }

        await base.Where_bitwise_binary_and(async);

        AssertMql(
            """
            Orders.{ "$match" : { "$expr" : { "$eq" : [{ "$bitAnd" : ["$_id", 10248] }, 10248] } } }
            """);
    }

    public override async Task Where_bitwise_binary_or(bool async)
    {
        if (!TestServer.SupportsBitwiseOperators)
        {
            return;
        }

        await base.Where_bitwise_binary_or(async);

        AssertMql(
            """
            Orders.{ "$match" : { "$expr" : { "$eq" : [{ "$bitOr" : ["$_id", 10248] }, 10248] } } }
            """);
    }

#if EF9
    public override async Task Where_bitwise_binary_xor(bool async)
    {
        if (!TestServer.SupportsBitwiseOperators)
        {
            return;
        }

        await base.Where_bitwise_binary_xor(async);

        AssertMql(
            """
            Orders.{ "$match" : { "$expr" : { "$eq" : [{ "$bitXor" : ["$_id", 1] }, 10249] } } }
            """);
    }

#endif

    public override async Task Select_bitwise_or_with_logical_or(bool async)
    {
        await base.Select_bitwise_or_with_logical_or(async);

        AssertMql(
            """
            Customers.{ "$sort" : { "_id" : 1 } }, { "$project" : { "CustomerID" : "$_id", "Value" : { "$or" : [{ "$or" : [{ "$eq" : ["$_id", { "$literal" : "ALFKI" }] }, { "$eq" : ["$_id", { "$literal" : "ANATR" }] }] }, { "$eq" : ["$_id", { "$literal" : "ANTON" }] }] }, "_id" : 0 } }
            """);
    }

    public override async Task Select_bitwise_and_with_logical_and(bool async)
    {
        await base.Select_bitwise_and_with_logical_and(async);

        AssertMql(
            """
            Customers.{ "$sort" : { "_id" : 1 } }, { "$project" : { "CustomerID" : "$_id", "Value" : { "$and" : [{ "$and" : [{ "$eq" : ["$_id", { "$literal" : "ALFKI" }] }, { "$eq" : ["$_id", { "$literal" : "ANATR" }] }] }, { "$eq" : ["$_id", { "$literal" : "ANTON" }] }] }, "_id" : 0 } }
            """);
    }

#endif

    public override async Task Handle_materialization_properly_when_more_than_two_query_sources_are_involved(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() =>
            base.Handle_materialization_properly_when_more_than_two_query_sources_are_involved(async));

        AssertMql(
        );
    }

    public override async Task Parameter_extraction_short_circuits_1(bool async)
    {
        await base.Parameter_extraction_short_circuits_1(async);

        AssertMql(
            """
            Orders.{ "$match" : { "$and" : [{ "_id" : { "$lt" : 10400 } }, { "$or" : [{ "_id" : { "$type" : -1 } }, { "$and" : [{ "OrderDate" : { "$ne" : null } }, { "$expr" : { "$eq" : [{ "$month" : "$OrderDate" }, { "$literal" : 7 }] } }, { "$expr" : { "$eq" : [{ "$year" : "$OrderDate" }, { "$literal" : 1996 }] } }] }] }] } }
            """,
            //
            """
            Orders.{ "$match" : { "_id" : { "$lt" : 10400 } } }
            """);
    }

    public override async Task Parameter_extraction_short_circuits_2(bool async)
    {
        await base.Parameter_extraction_short_circuits_2(async);

        AssertMql(
            """
            Orders.{ "$match" : { "$and" : [{ "_id" : { "$lt" : 10400 } }, { "OrderDate" : { "$ne" : null } }, { "$expr" : { "$eq" : [{ "$month" : "$OrderDate" }, { "$literal" : 7 }] } }, { "$expr" : { "$eq" : [{ "$year" : "$OrderDate" }, { "$literal" : 1996 }] } }] } }
            """,
            //
            """
            Orders.{ "$match" : { "_id" : { "$type" : -1 } } }
            """);
    }

    public override async Task Parameter_extraction_short_circuits_3(bool async)
    {
        await base.Parameter_extraction_short_circuits_3(async);

#if EF8
        AssertMql(
            """
            Orders.{ "$match" : { "$or" : [{ "_id" : { "$lt" : 10400 } }, { "_id" : { "$type" : -1 } }, { "$and" : [{ "OrderDate" : { "$ne" : null } }, { "$expr" : { "$eq" : [{ "$month" : "$OrderDate" }, { "$literal" : 7 }] } }, { "$expr" : { "$eq" : [{ "$year" : "$OrderDate" }, { "$literal" : 1996 }] } }] }] } }
            """,
            //
            """
            Orders.{ "$match" : { } }
            """);
    #else
        AssertMql(
            """
            Orders.{ "$match" : { "$or" : [{ "_id" : { "$lt" : 10400 } }, { "$and" : [{ "OrderDate" : { "$ne" : null } }, { "$expr" : { "$eq" : [{ "$month" : "$OrderDate" }, { "$literal" : 7 }] } }, { "$expr" : { "$eq" : [{ "$year" : "$OrderDate" }, { "$literal" : 1996 }] } }] }] } }
            """,
            //
            """
            Orders.{ "$match" : { } }
            """);
#endif
    }

    public override async Task Subquery_member_pushdown_does_not_change_original_subquery_model(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.Subquery_member_pushdown_does_not_change_original_subquery_model(async));

        AssertMql(
        );
    }

    public override async Task Subquery_member_pushdown_does_not_change_original_subquery_model2(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.Subquery_member_pushdown_does_not_change_original_subquery_model2(async));

        AssertMql(
        );
    }

    public override async Task Query_expression_with_to_string_and_contains(bool async)
    {
        await base.Query_expression_with_to_string_and_contains(async);

        AssertMql(
            """
            Orders.{ "$match" : { "$and" : [{ "OrderDate" : { "$ne" : null } }, { "$expr" : { "$regexMatch" : { "input" : { "$toString" : "$EmployeeID" }, "regex" : { "$regularExpression" : { "pattern" : "7", "options" : "s" } } } } }] } }, { "$project" : { "CustomerID" : "$CustomerID", "_id" : 0 } }
            """);
    }

    public override async Task Select_expression_long_to_string(bool async)
    {
        await base.Select_expression_long_to_string(async);
        AssertMql(
            """
            Orders.{ "$match" : { "OrderDate" : { "$ne" : null } } }, { "$project" : { "ShipName" : { "$toString" : "$_id" }, "_id" : 0 } }
            """);
    }

    public override async Task Select_expression_int_to_string(bool async)
    {
        await base.Select_expression_int_to_string(async);
        AssertMql(
            """
            Orders.{ "$match" : { "OrderDate" : { "$ne" : null } } }, { "$project" : { "ShipName" : { "$toString" : "$_id" }, "_id" : 0 } }
            """);
    }

    public override async Task ToString_with_formatter_is_evaluated_on_the_client(bool async)
    {
        await AssertTranslationFailed(() =>
            base.ToString_with_formatter_is_evaluated_on_the_client(async));
    }

    public override async Task Select_expression_other_to_string(bool async)
    {
        await base.Select_expression_other_to_string(async);

        // D-TOSTRING: only the receiver is projected (under the member alias); DateTime.ToString() is evaluated client-side (.NET formatting, not the
        // driver's ISO $toString).
        AssertMql(
            """
            Orders.{ "$match" : { "OrderDate" : { "$ne" : null } } }, { "$project" : { "ShipName" : "$OrderDate", "_id" : 0 } }
            """);
    }

    public override async Task Select_expression_date_add_year(bool async)
    {
        await base.Select_expression_date_add_year(async);

        AssertMql(
            """
            Orders.{ "$match" : { "OrderDate" : { "$ne" : null } } }, { "$project" : { "OrderDate" : { "$dateAdd" : { "startDate" : "$OrderDate", "unit" : "year", "amount" : 1 } }, "_id" : 0 } }
            """);
    }

    public override async Task Select_expression_datetime_add_month(bool async)
    {
        await base.Select_expression_datetime_add_month(async);

        AssertMql(
            """
            Orders.{ "$match" : { "OrderDate" : { "$ne" : null } } }, { "$project" : { "OrderDate" : { "$dateAdd" : { "startDate" : "$OrderDate", "unit" : "month", "amount" : 1 } }, "_id" : 0 } }
            """);
    }

    public override async Task Select_expression_datetime_add_hour(bool async)
    {
        await base.Select_expression_datetime_add_hour(async);

        AssertMql(
            """
            Orders.{ "$match" : { "OrderDate" : { "$ne" : null } } }, { "$project" : { "OrderDate" : { "$dateAdd" : { "startDate" : "$OrderDate", "unit" : "hour", "amount" : 1.0 } }, "_id" : 0 } }
            """);
    }

    public override async Task Select_expression_datetime_add_minute(bool async)
    {
        await base.Select_expression_datetime_add_minute(async);

        AssertMql(
            """
            Orders.{ "$match" : { "OrderDate" : { "$ne" : null } } }, { "$project" : { "OrderDate" : { "$dateAdd" : { "startDate" : "$OrderDate", "unit" : "minute", "amount" : 1.0 } }, "_id" : 0 } }
            """);
    }

    public override async Task Select_expression_datetime_add_second(bool async)
    {
        await base.Select_expression_datetime_add_second(async);

        AssertMql(
            """
            Orders.{ "$match" : { "OrderDate" : { "$ne" : null } } }, { "$project" : { "OrderDate" : { "$dateAdd" : { "startDate" : "$OrderDate", "unit" : "second", "amount" : 1.0 } }, "_id" : 0 } }
            """);
    }

    public override async Task Select_expression_date_add_milliseconds_above_the_range(bool async)
    {
        await base.Select_expression_date_add_milliseconds_above_the_range(async);

        AssertMql(
            """
            Orders.{ "$match" : { "OrderDate" : { "$ne" : null } } }, { "$project" : { "OrderDate" : { "$dateAdd" : { "startDate" : "$OrderDate", "unit" : "millisecond", "amount" : 1000000000000.0 } }, "_id" : 0 } }
            """);
    }

    public override async Task Select_expression_date_add_milliseconds_below_the_range(bool async)
    {
        await base.Select_expression_date_add_milliseconds_below_the_range(async);

        AssertMql(
            """
            Orders.{ "$match" : { "OrderDate" : { "$ne" : null } } }, { "$project" : { "OrderDate" : { "$dateAdd" : { "startDate" : "$OrderDate", "unit" : "millisecond", "amount" : -1000000000000.0 } }, "_id" : 0 } }
            """);
    }

    public override async Task Select_expression_date_add_milliseconds_large_number_divided(bool async)
    {
        await base.Select_expression_date_add_milliseconds_large_number_divided(async);

        AssertMql(
            """
            Orders.{ "$match" : { "OrderDate" : { "$ne" : null } } }, { "$project" : { "OrderDate" : { "$dateAdd" : { "startDate" : { "$dateAdd" : { "startDate" : "$OrderDate", "unit" : "day", "amount" : { "$trunc" : { "$divide" : [{ "$millisecond" : "$OrderDate" }, 86400000] } } } }, "unit" : "millisecond", "amount" : { "$mod" : [{ "$millisecond" : "$OrderDate" }, 86400000] } } }, "_id" : 0 } }
            """);
    }

    public override async Task Add_minutes_on_constant_value(bool async)
    {
        await base.Add_minutes_on_constant_value(async);

        AssertMql(
            """
            Orders.{ "$match" : { "_id" : { "$lt" : 10500 } } }, { "$sort" : { "_id" : 1 } }, { "$project" : { "Test" : { "$dateAdd" : { "startDate" : { "$date" : { "$numberLong" : "-2208988800000" } }, "unit" : "minute", "amount" : { "$mod" : ["$_id", 25] } } }, "_id" : 0 } }
            """);
    }

    public override async Task Select_expression_references_are_updated_correctly_with_subquery(bool async)
    {
        await base.Select_expression_references_are_updated_correctly_with_subquery(async);

        AssertMql(
            """
            Orders.{ "$match" : { "OrderDate" : { "$ne" : null } } }, { "$group" : { "_id" : { "_v" : { "$ifNull" : [{ "$year" : "$OrderDate" }, null] } } } }, { "$project" : { "_v" : "$_id._v", "_id" : 0 } }, { "$match" : { "$expr" : { "$and" : [{ "$gt" : ["$_v", null] }, { "$lt" : ["$_v", { "$literal" : 2017 }] }] } } }
            """);
    }

    public override async Task DefaultIfEmpty_in_subquery(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.DefaultIfEmpty_in_subquery(async));

        AssertMql(
        );
    }

    public override async Task DefaultIfEmpty_in_subquery_not_correlated(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.DefaultIfEmpty_in_subquery_not_correlated(async));

        AssertMql(
        );
    }

    public override async Task DefaultIfEmpty_in_subquery_nested(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.DefaultIfEmpty_in_subquery_nested(async));

        AssertMql(
        );
    }

    public override async Task DefaultIfEmpty_in_subquery_nested_filter_order_comparison(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.DefaultIfEmpty_in_subquery_nested_filter_order_comparison(async));

        AssertMql(
        );
    }

    public override async Task OrderBy_skip_take(bool async)
    {
        await base.OrderBy_skip_take(async);

        AssertMql(
            """
            Customers.{ "$sort" : { "ContactTitle" : 1, "ContactName" : 1 } }, { "$skip" : 5 }, { "$limit" : 8 }
            """);
    }

    public override async Task OrderBy_skip_skip_take(bool async)
    {
        await base.OrderBy_skip_skip_take(async);

        AssertMql(
            """
            Customers.{ "$sort" : { "ContactTitle" : 1, "ContactName" : 1 } }, { "$skip" : 5 }, { "$skip" : 8 }, { "$limit" : 3 }
            """);
    }

    public override async Task OrderBy_skip_take_take(bool async)
    {
        await base.OrderBy_skip_take_take(async);

        AssertMql(
            """
            Customers.{ "$sort" : { "ContactTitle" : 1, "ContactName" : 1 } }, { "$skip" : 5 }, { "$limit" : 8 }, { "$limit" : 3 }
            """);
    }

    public override async Task OrderBy_skip_take_take_take_take(bool async)
    {
        await base.OrderBy_skip_take_take_take_take(async);

        AssertMql(
            """
            Customers.{ "$sort" : { "ContactTitle" : 1, "ContactName" : 1 } }, { "$skip" : 5 }, { "$limit" : 15 }, { "$limit" : 10 }, { "$limit" : 8 }, { "$limit" : 5 }
            """);
    }

    public override async Task OrderBy_skip_take_skip_take_skip(bool async)
    {
        await base.OrderBy_skip_take_skip_take_skip(async);

        AssertMql(
            """
            Customers.{ "$sort" : { "ContactTitle" : 1, "ContactName" : 1 } }, { "$skip" : 5 }, { "$limit" : 15 }, { "$skip" : 2 }, { "$limit" : 8 }, { "$skip" : 5 }
            """);
    }

    public override async Task OrderBy_skip_take_distinct(bool async)
    {
        await base.OrderBy_skip_take_distinct(async);

        AssertMql(
            """
            Customers.{ "$sort" : { "ContactTitle" : 1, "ContactName" : 1 } }, { "$skip" : 5 }, { "$limit" : 15 }, { "$group" : { "_id" : "$$ROOT" } }, { "$replaceRoot" : { "newRoot" : "$_id" } }
            """);
    }

    public override async Task OrderBy_coalesce_take_distinct(bool async)
    {
        await base.OrderBy_coalesce_take_distinct(async);

        AssertMql(
            """
            Products.{ "$set" : { "__sort0" : { "$ifNull" : ["$UnitPrice", { "$literal" : { "$numberDecimal" : "0" } }] } } }, { "$sort" : { "__sort0" : 1 } }, { "$unset" : ["__sort0"] }, { "$limit" : 15 }, { "$group" : { "_id" : "$$ROOT" } }, { "$replaceRoot" : { "newRoot" : "$_id" } }
            """);
    }

    public override async Task OrderBy_coalesce_skip_take_distinct(bool async)
    {
        await base.OrderBy_coalesce_skip_take_distinct(async);

        AssertMql(
            """
            Products.{ "$set" : { "__sort0" : { "$ifNull" : ["$UnitPrice", { "$literal" : { "$numberDecimal" : "0" } }] } } }, { "$sort" : { "__sort0" : 1 } }, { "$unset" : ["__sort0"] }, { "$skip" : 5 }, { "$limit" : 15 }, { "$group" : { "_id" : "$$ROOT" } }, { "$replaceRoot" : { "newRoot" : "$_id" } }
            """);
    }

    public override async Task OrderBy_coalesce_skip_take_distinct_take(bool async)
    {
        await base.OrderBy_coalesce_skip_take_distinct_take(async);

        AssertMql(
            """
            Products.{ "$set" : { "__sort0" : { "$ifNull" : ["$UnitPrice", { "$literal" : { "$numberDecimal" : "0" } }] } } }, { "$sort" : { "__sort0" : 1 } }, { "$unset" : ["__sort0"] }, { "$skip" : 5 }, { "$limit" : 15 }, { "$group" : { "_id" : "$$ROOT" } }, { "$replaceRoot" : { "newRoot" : "$_id" } }, { "$limit" : 5 }
            """);
    }

    public override async Task OrderBy_skip_take_distinct_orderby_take(bool async)
    {
        await base.OrderBy_skip_take_distinct_orderby_take(async);

        AssertMql(
            """
            Customers.{ "$sort" : { "ContactTitle" : 1, "ContactName" : 1 } }, { "$skip" : 5 }, { "$limit" : 15 }, { "$group" : { "_id" : "$$ROOT" } }, { "$replaceRoot" : { "newRoot" : "$_id" } }, { "$sort" : { "ContactTitle" : 1 } }, { "$limit" : 8 }
            """);
    }

    public override async Task No_orderby_added_for_fully_translated_manually_constructed_LOJ(bool async)
    {
        // Failed: Throws ExpressionNotSupportedException (query not translated)
        await base.No_orderby_added_for_fully_translated_manually_constructed_LOJ(async);
        AssertMql(
            """
            Employees.{ "$lookup" : { "from" : "Employees", "localField" : "_id", "foreignField" : "ReportsTo", "as" : "_lookup_Employee" } }, { "$unwind" : { "path" : "$_lookup_Employee", "preserveNullAndEmptyArrays" : true } }, { "$project" : { "City1" : "$City", "City2" : "$_lookup_Employee.City", "_id" : 0 } }
            """);
    }

    public override async Task No_orderby_added_for_client_side_GroupJoin_dependent_to_principal_LOJ(bool async)
    {
        await base.No_orderby_added_for_client_side_GroupJoin_dependent_to_principal_LOJ(async);

        AssertMql();
    }

    public override async Task
        No_orderby_added_for_client_side_GroupJoin_dependent_to_principal_LOJ_with_additional_join_condition1(
            bool async)
    {
        await base.No_orderby_added_for_client_side_GroupJoin_dependent_to_principal_LOJ_with_additional_join_condition1(async);

        AssertMql();
    }

    public override async Task
        No_orderby_added_for_client_side_GroupJoin_dependent_to_principal_LOJ_with_additional_join_condition2(
            bool async)
    {
        await base.No_orderby_added_for_client_side_GroupJoin_dependent_to_principal_LOJ_with_additional_join_condition2(async);

        AssertMql();
    }

    public override async Task Orderby_added_for_client_side_GroupJoin_principal_to_dependent_LOJ(bool async)
    {
        await base.Orderby_added_for_client_side_GroupJoin_principal_to_dependent_LOJ(async);

        AssertMql();
    }

    public override async Task Contains_with_DateTime_Date(bool async)
    {
        // Force the DateTime to be UTC since Mongo will otherwise convert from local to UTC on insertion
        var dates = new[]
        {
            new DateTime(1996, 07, 04, 0, 0, 0, DateTimeKind.Utc), new DateTime(1996, 07, 16, 0, 0, 0, DateTimeKind.Utc)
        };

        await AssertQuery(
            async,
            ss => ss.Set<Order>().Where(e => dates.Contains(e.OrderDate!.Value.Date)));

        dates = [new DateTime(1996, 07, 04, 0, 0, 0, DateTimeKind.Utc)];

        await AssertQuery(
            async,
            ss => ss.Set<Order>().Where(e => dates.Contains(e.OrderDate!.Value.Date)));

        AssertMql(
            """
            Orders.{ "$match" : { "$expr" : { "$in" : [{ "$dateTrunc" : { "date" : "$OrderDate", "unit" : "day" } }, { "$literal" : [{ "$date" : "1996-07-04T00:00:00Z" }, { "$date" : "1996-07-16T00:00:00Z" }] }] } } }
            """,
            //
            """
            Orders.{ "$match" : { "$expr" : { "$in" : [{ "$dateTrunc" : { "date" : "$OrderDate", "unit" : "day" } }, { "$literal" : [{ "$date" : "1996-07-04T00:00:00Z" }] }] } } }
            """);
    }

    public override async Task Contains_with_subquery_involving_join_binds_to_correct_table(bool async)
    {
        await AssertNoMultiCollectionQuerySupport(() => base.Contains_with_subquery_involving_join_binds_to_correct_table(async));
    }

    public override async Task Complex_query_with_repeated_query_model_compiles_correctly(bool async)
    {
        // Fails: Not throwing expected translation failed exception from EF, but still throws EF-X002
        await AssertTranslationFailed(() =>
            base.Complex_query_with_repeated_query_model_compiles_correctly(async));

        if (MongoSpecTestHelpers.IsNativeOnly)
        {
            AssertMql();
        }
        else
        {
            AssertMql(
                """
                        Customers.
                        """);
        }
    }

    public override async Task Complex_query_with_repeated_nested_query_model_compiles_correctly(bool async)
    {
        // Fails: Not throwing expected translation failed exception from EF, but still throws EF-X002
        await AssertTranslationFailed(() =>
            base.Complex_query_with_repeated_nested_query_model_compiles_correctly(async));

        if (MongoSpecTestHelpers.IsNativeOnly)
        {
            AssertMql();
        }
        else
        {
            AssertMql(
                """
                        Customers.
                        """);
        }
    }

    public override async Task Anonymous_member_distinct_where(bool async)
    {
        await base.Anonymous_member_distinct_where(async);

        AssertMql(
            """
            Customers.{ "$group" : { "_id" : { "CustomerID" : { "$ifNull" : ["$_id", null] } } } }, { "$project" : { "CustomerID" : "$_id.CustomerID", "_id" : 0 } }, { "$match" : { "CustomerID" : { "$eq" : "ALFKI" } } }
            """);
    }

    public override async Task Anonymous_member_distinct_orderby(bool async)
    {
        await base.Anonymous_member_distinct_orderby(async);

        AssertMql(
            """
            Customers.{ "$group" : { "_id" : { "CustomerID" : { "$ifNull" : ["$_id", null] } } } }, { "$project" : { "CustomerID" : "$_id.CustomerID", "_id" : 0 } }, { "$sort" : { "CustomerID" : 1 } }
            """);
    }

    public override async Task Anonymous_member_distinct_result(bool async)
    {
        await base.Anonymous_member_distinct_result(async);

        AssertMql(
            """
            Customers.{ "$group" : { "_id" : { "CustomerID" : { "$ifNull" : ["$_id", null] } } } }, { "$project" : { "CustomerID" : "$_id.CustomerID", "_id" : 0 } }, { "$match" : { "CustomerID" : { "$regularExpression" : { "pattern" : "^A", "options" : "s" } } } }, { "$count" : "v" }
            """);
    }

    public override async Task Anonymous_complex_distinct_where(bool async)
    {
        await base.Anonymous_complex_distinct_where(async);

        AssertMql(
            """
            Customers.{ "$group" : { "_id" : { "A" : { "$concat" : [{ "$ifNull" : ["$_id", ""] }, { "$ifNull" : ["$City", ""] }] } } } }, { "$project" : { "A" : "$_id.A", "_id" : 0 } }, { "$match" : { "$expr" : { "$eq" : ["$A", { "$literal" : "ALFKIBerlin" }] } } }
            """);
    }

    public override async Task Anonymous_complex_distinct_orderby(bool async)
    {
        await base.Anonymous_complex_distinct_orderby(async);

        AssertMql(
            """
            Customers.{ "$group" : { "_id" : { "A" : { "$concat" : [{ "$ifNull" : ["$_id", ""] }, { "$ifNull" : ["$City", ""] }] } } } }, { "$project" : { "A" : "$_id.A", "_id" : 0 } }, { "$sort" : { "A" : 1 } }
            """);
    }

    public override async Task Anonymous_complex_distinct_result(bool async)
    {
        await base.Anonymous_complex_distinct_result(async);

        AssertMql(
            """
            Customers.{ "$group" : { "_id" : { "A" : { "$concat" : [{ "$ifNull" : ["$_id", ""] }, { "$ifNull" : ["$City", ""] }] } } } }, { "$project" : { "A" : "$_id.A", "_id" : 0 } }, { "$match" : { "A" : { "$regularExpression" : { "pattern" : "^A", "options" : "s" } } } }, { "$count" : "v" }
            """);
    }

    public override async Task Anonymous_complex_orderby(bool async)
    {
        await base.Anonymous_complex_orderby(async);

        AssertMql(
            """
            Customers.{ "$set" : { "__sort0" : { "$concat" : [{ "$ifNull" : ["$_id", ""] }, { "$ifNull" : ["$City", ""] }] } } }, { "$sort" : { "__sort0" : 1 } }, { "$unset" : ["__sort0"] }, { "$project" : { "A" : { "$concat" : [{ "$ifNull" : ["$_id", ""] }, { "$ifNull" : ["$City", ""] }] }, "_id" : 0 } }
            """);
    }

    public override async Task Anonymous_subquery_orderby(bool async)
    {
        // Fails: Subquery selection EF-X001
        await AssertTranslationFailed(() => base.Anonymous_projection_skip_take_empty_collection_FirstOrDefault(async));

        AssertMql(
        );
    }

    public override async Task DTO_member_distinct_where(bool async)
    {
        await base.DTO_member_distinct_where(async);

        AssertMql(
            """
            Customers.{ "$group" : { "_id" : { "Property" : { "$ifNull" : ["$_id", null] } } } }, { "$project" : { "Property" : "$_id.Property", "_id" : 0 } }, { "$match" : { "Property" : { "$eq" : "ALFKI" } } }
            """);
    }

    public override async Task DTO_member_distinct_orderby(bool async)
    {
        await base.DTO_member_distinct_orderby(async);

        AssertMql(
            """
            Customers.{ "$group" : { "_id" : { "Property" : { "$ifNull" : ["$_id", null] } } } }, { "$project" : { "Property" : "$_id.Property", "_id" : 0 } }, { "$sort" : { "Property" : 1 } }
            """);
    }

    public override async Task DTO_member_distinct_result(bool async)
    {
        await base.DTO_member_distinct_result(async);

        AssertMql(
            """
            Customers.{ "$group" : { "_id" : { "Property" : { "$ifNull" : ["$_id", null] } } } }, { "$project" : { "Property" : "$_id.Property", "_id" : 0 } }, { "$match" : { "Property" : { "$regularExpression" : { "pattern" : "^A", "options" : "s" } } } }, { "$count" : "v" }
            """);
    }

    public override async Task DTO_complex_distinct_where(bool async)
    {
        await base.DTO_complex_distinct_where(async);

        AssertMql(
            """
            Customers.{ "$group" : { "_id" : { "Property" : { "$concat" : [{ "$ifNull" : ["$_id", ""] }, { "$ifNull" : ["$City", ""] }] } } } }, { "$project" : { "Property" : "$_id.Property", "_id" : 0 } }, { "$match" : { "$expr" : { "$eq" : ["$Property", { "$literal" : "ALFKIBerlin" }] } } }
            """);
    }

    public override async Task DTO_complex_distinct_orderby(bool async)
    {
        await base.DTO_complex_distinct_orderby(async);

        AssertMql(
            """
            Customers.{ "$group" : { "_id" : { "Property" : { "$concat" : [{ "$ifNull" : ["$_id", ""] }, { "$ifNull" : ["$City", ""] }] } } } }, { "$project" : { "Property" : "$_id.Property", "_id" : 0 } }, { "$sort" : { "Property" : 1 } }
            """);
    }

    public override async Task DTO_complex_distinct_result(bool async)
    {
        await base.DTO_complex_distinct_result(async);

        AssertMql(
            """
            Customers.{ "$group" : { "_id" : { "Property" : { "$concat" : [{ "$ifNull" : ["$_id", ""] }, { "$ifNull" : ["$City", ""] }] } } } }, { "$project" : { "Property" : "$_id.Property", "_id" : 0 } }, { "$match" : { "Property" : { "$regularExpression" : { "pattern" : "^A", "options" : "s" } } } }, { "$count" : "v" }
            """);
    }

    public override async Task DTO_complex_orderby(bool async)
    {
        await base.DTO_complex_orderby(async);

        AssertMql(
            """
            Customers.{ "$set" : { "__sort0" : { "$concat" : [{ "$ifNull" : ["$_id", ""] }, { "$ifNull" : ["$City", ""] }] } } }, { "$sort" : { "__sort0" : 1 } }, { "$unset" : ["__sort0"] }, { "$project" : { "Property" : { "$concat" : [{ "$ifNull" : ["$_id", ""] }, { "$ifNull" : ["$City", ""] }] }, "_id" : 0 } }
            """);
    }

    public override async Task DTO_subquery_orderby(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.DTO_subquery_orderby(async));

        AssertMql(
        );
    }

    public override async Task Include_with_orderby_skip_preserves_ordering(bool async)
    {
        await base.Include_with_orderby_skip_preserves_ordering(async);
        AssertMql(
            """
            Customers.{ "$match" : { "$and" : [{ "_id" : { "$ne" : "VAFFE" } }, { "_id" : { "$ne" : "DRACD" } }] } }, { "$sort" : { "City" : 1, "_id" : 1 } }, { "$skip" : 40 }, { "$limit" : 5 }, { "$lookup" : { "from" : "Orders", "localField" : "_id", "foreignField" : "CustomerID", "as" : "_lookup_Orders" } }
            """);
    }

    public override async Task Int16_parameter_can_be_used_for_int_column(bool async)
    {
        await base.Int16_parameter_can_be_used_for_int_column(async);

        AssertMql(
            """
            Orders.{ "$match" : { "_id" : { "$eq" : 10300 } } }
            """);
    }

    public override async Task Subquery_is_null_translated_correctly(bool async)
    {
        await AssertNoMultiCollectionQuerySupport(() => base.Subquery_is_null_translated_correctly(async));
    }

    public override async Task Subquery_is_not_null_translated_correctly(bool async)
    {
        await AssertNoMultiCollectionQuerySupport(() => base.Subquery_is_not_null_translated_correctly(async));
    }

    public override async Task Select_take_average(bool async)
    {
        await base.Select_take_average(async);

        AssertMql(
            """
            Orders.{ "$sort" : { "_id" : 1 } }, { "$limit" : 10 }, { "$project" : { "_id" : "$_id" } }, { "$group" : { "_id" : null, "v" : { "$avg" : "$_id" } } }
            """);
    }

    public override async Task Select_take_count(bool async)
    {
        await base.Select_take_count(async);

        AssertMql(
            """
            Customers.{ "$limit" : 7 }, { "$count" : "v" }
            """);
    }

    public override async Task Select_orderBy_take_count(bool async)
    {
        await base.Select_orderBy_take_count(async);

        AssertMql(
            """
            Customers.{ "$sort" : { "Country" : 1 } }, { "$limit" : 7 }, { "$count" : "v" }
            """);
    }

    public override async Task Select_take_long_count(bool async)
    {
        await base.Select_take_long_count(async);

        AssertMql(
            """
            Customers.{ "$limit" : 7 }, { "$count" : "v" }
            """);
    }

    public override async Task Select_orderBy_take_long_count(bool async)
    {
        await base.Select_orderBy_take_long_count(async);

        AssertMql(
            """
            Customers.{ "$sort" : { "Country" : 1 } }, { "$limit" : 7 }, { "$count" : "v" }
            """);
    }

    public override async Task Select_take_max(bool async)
    {
        await base.Select_take_max(async);

        AssertMql(
            """
            Orders.{ "$sort" : { "_id" : 1 } }, { "$limit" : 10 }, { "$project" : { "_id" : "$_id" } }, { "$group" : { "_id" : null, "v" : { "$max" : { "_v" : "$_id" } } } }
            """);
    }

    public override async Task Select_take_min(bool async)
    {
        await base.Select_take_min(async);

        AssertMql(
            """
            Orders.{ "$sort" : { "_id" : 1 } }, { "$limit" : 10 }, { "$project" : { "_id" : "$_id" } }, { "$group" : { "_id" : null, "v" : { "$min" : { "_v" : "$_id" } } } }
            """);
    }

    public override async Task Select_take_sum(bool async)
    {
        await base.Select_take_sum(async);

        AssertMql(
            """
            Orders.{ "$sort" : { "_id" : 1 } }, { "$limit" : 10 }, { "$project" : { "_id" : "$_id" } }, { "$group" : { "_id" : null, "v" : { "$sum" : "$_id" } } }
            """);
    }

    public override async Task Select_skip_average(bool async)
    {
        await base.Select_skip_average(async);

        AssertMql(
            """
            Orders.{ "$sort" : { "_id" : 1 } }, { "$skip" : 10 }, { "$project" : { "_id" : "$_id" } }, { "$group" : { "_id" : null, "v" : { "$avg" : "$_id" } } }
            """);
    }

    public override async Task Select_skip_count(bool async)
    {
        await base.Select_skip_count(async);

        AssertMql(
            """
            Customers.{ "$skip" : 7 }, { "$count" : "v" }
            """);
    }

    public override async Task Select_orderBy_skip_count(bool async)
    {
        await base.Select_orderBy_skip_count(async);

        AssertMql(
            """
            Customers.{ "$sort" : { "Country" : 1 } }, { "$skip" : 7 }, { "$count" : "v" }
            """);
    }

    public override async Task Select_skip_long_count(bool async)
    {
        await base.Select_skip_long_count(async);

        AssertMql(
            """
            Customers.{ "$skip" : 7 }, { "$count" : "v" }
            """);
    }

    public override async Task Select_orderBy_skip_long_count(bool async)
    {
        await base.Select_orderBy_skip_long_count(async);

        AssertMql(
            """
            Customers.{ "$sort" : { "Country" : 1 } }, { "$skip" : 7 }, { "$count" : "v" }
            """);
    }

    public override async Task Select_skip_max(bool async)
    {
        await base.Select_skip_max(async);

        AssertMql(
            """
            Orders.{ "$sort" : { "_id" : 1 } }, { "$skip" : 10 }, { "$project" : { "_id" : "$_id" } }, { "$group" : { "_id" : null, "v" : { "$max" : { "_v" : "$_id" } } } }
            """);
    }

    public override async Task Select_skip_min(bool async)
    {
        await base.Select_skip_min(async);

        AssertMql(
            """
            Orders.{ "$sort" : { "_id" : 1 } }, { "$skip" : 10 }, { "$project" : { "_id" : "$_id" } }, { "$group" : { "_id" : null, "v" : { "$min" : { "_v" : "$_id" } } } }
            """);
    }

    public override async Task Select_skip_sum(bool async)
    {
        await base.Select_skip_sum(async);

        AssertMql(
            """
            Orders.{ "$sort" : { "_id" : 1 } }, { "$skip" : 10 }, { "$project" : { "_id" : "$_id" } }, { "$group" : { "_id" : null, "v" : { "$sum" : "$_id" } } }
            """);
    }

    public override async Task Select_distinct_average(bool async)
    {
        await base.Select_distinct_average(async);

        AssertMql(
            """
            Orders.{ "$group" : { "_id" : { "_id" : "$_id" } } }, { "$project" : { "_id" : "$_id._id" } }, { "$group" : { "_id" : null, "v" : { "$avg" : "$_id" } } }
            """);
    }

    public override async Task Select_distinct_count(bool async)
    {
        await base.Select_distinct_count(async);

        AssertMql(
            """
            Customers.{ "$group" : { "_id" : "$$ROOT" } }, { "$replaceRoot" : { "newRoot" : "$_id" } }, { "$count" : "v" }
            """);
    }

    public override async Task Select_distinct_long_count(bool async)
    {
        await base.Select_distinct_long_count(async);

        AssertMql(
            """
            Customers.{ "$group" : { "_id" : "$$ROOT" } }, { "$replaceRoot" : { "newRoot" : "$_id" } }, { "$count" : "v" }
            """);
    }

    public override async Task Select_distinct_max(bool async)
    {
        await base.Select_distinct_max(async);

        AssertMql(
            """
            Orders.{ "$group" : { "_id" : { "_id" : "$_id" } } }, { "$project" : { "_id" : "$_id._id" } }, { "$group" : { "_id" : null, "v" : { "$max" : { "_v" : "$_id" } } } }
            """);
    }

    public override async Task Select_distinct_min(bool async)
    {
        await base.Select_distinct_min(async);

        AssertMql(
            """
            Orders.{ "$group" : { "_id" : { "_id" : "$_id" } } }, { "$project" : { "_id" : "$_id._id" } }, { "$group" : { "_id" : null, "v" : { "$min" : { "_v" : "$_id" } } } }
            """);
    }

    public override async Task Select_distinct_sum(bool async)
    {
        await base.Select_distinct_sum(async);

        AssertMql(
            """
            Orders.{ "$group" : { "_id" : { "_id" : "$_id" } } }, { "$project" : { "_id" : "$_id._id" } }, { "$group" : { "_id" : null, "v" : { "$sum" : "$_id" } } }
            """);
    }

    public override async Task Comparing_to_fixed_string_parameter(bool async)
    {
        await base.Comparing_to_fixed_string_parameter(async);

        AssertMql(
            """
            Customers.{ "$match" : { "_id" : { "$regularExpression" : { "pattern" : "^A", "options" : "s" } } } }, { "$project" : { "_id" : "$_id" } }
            """);
    }

    public override async Task Comparing_entities_using_Equals(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.Comparing_entities_using_Equals(async));

        AssertMql(
        );
    }

    public override async Task Comparing_different_entity_types_using_Equals(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.Comparing_different_entity_types_using_Equals(async));

        AssertMql(
        );
    }

    public override async Task Comparing_entity_to_null_using_Equals(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() =>
            base.Comparing_entity_to_null_using_Equals(async));

        if (MongoSpecTestHelpers.IsNativeOnly)
        {
            AssertMql();
        }
        else
        {
            AssertMql(
                """
                        Customers.
                        """);
        }
    }

    public override async Task Comparing_navigations_using_Equals(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.Comparing_navigations_using_Equals(async));

        AssertMql(
        );
    }

    public override async Task Comparing_navigations_using_static_Equals(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.Comparing_navigations_using_static_Equals(async));

        AssertMql(
        );
    }

    public override async Task Comparing_non_matching_entities_using_Equals(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.Comparing_non_matching_entities_using_Equals(async));

        AssertMql(
        );
    }

    public override async Task Comparing_non_matching_collection_navigations_using_Equals(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.Comparing_non_matching_collection_navigations_using_Equals(async));
        AssertMql(
        );
    }

    public override async Task Comparing_collection_navigation_to_null(bool async)
    {
        // The aggregate or quantifier over the navigation collection reads a `$lookup` array; the base test checks the rows.
        await base.Comparing_collection_navigation_to_null(async);

        AssertMql(
            """
            Customers.{ "$lookup" : { "from" : "Orders", "localField" : "_id", "foreignField" : "CustomerID", "as" : "_lookup_Orders" } }, { "$match" : { "$expr" : { "$eq" : [{ "$ifNull" : ["$_lookup_Orders", null] }, null] } } }, { "$project" : { "_id" : "$_id" } }
            """);
    }

    public override async Task Comparing_collection_navigation_to_null_complex(bool async)
    {
        await Assert.ThrowsAnyAsync<Exception>(() => base.Comparing_collection_navigation_to_null_complex(async));

        if (MongoSpecTestHelpers.IsNativeOnly)
        {
            AssertMql();
        }
        else
        {
            AssertMql(
                """
                OrderDetails.
                """);
        }
    }

    public override async Task Compare_collection_navigation_with_itself(bool async)
    {
        await base.Compare_collection_navigation_with_itself(async);

        AssertMql(
            """
            Customers.{ "$match" : { "$and" : [{ "_id" : { "$regularExpression" : { "pattern" : "^A", "options" : "s" } } }, { "$expr" : { "$eq" : ["$$ROOT", "$$ROOT"] } }] } }, { "$project" : { "_id" : "$_id" } }
            """);
    }

    public override async Task Compare_two_collection_navigations_with_different_query_sources(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.Compare_two_collection_navigations_with_different_query_sources(async));

        AssertMql(
        );
    }

    public override async Task Compare_two_collection_navigations_using_equals(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.Compare_two_collection_navigations_using_equals(async));

        AssertMql(
        );
    }

    public override async Task Compare_two_collection_navigations_with_different_property_chains(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.Compare_two_collection_navigations_with_different_property_chains(async));

        AssertMql(
        );
    }

    public override async Task OrderBy_ThenBy_same_column_different_direction(bool async)
    {
        await base.OrderBy_ThenBy_same_column_different_direction(async);

        AssertMql(
            """
            Customers.{ "$match" : { "_id" : { "$regularExpression" : { "pattern" : "^A", "options" : "s" } } } }, { "$sort" : { "_id" : 1 } }, { "$project" : { "_id" : "$_id" } }
            """);
    }

    public override async Task OrderBy_OrderBy_same_column_different_direction(bool async)
    {
        await base.OrderBy_OrderBy_same_column_different_direction(async);

        AssertMql(
            """
            Customers.{ "$match" : { "_id" : { "$regularExpression" : { "pattern" : "^A", "options" : "s" } } } }, { "$sort" : { "_id" : -1 } }, { "$project" : { "_id" : "$_id" } }
            """);
    }

    public override async Task Complex_nested_query_doesnt_try_binding_to_grandparent_when_parent_returns_complex_result(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() =>
            base.Complex_nested_query_doesnt_try_binding_to_grandparent_when_parent_returns_complex_result(async));

        AssertMql(
        );
    }

    public override async Task Complex_nested_query_properly_binds_to_grandparent_when_parent_returns_scalar_result(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() =>
            base.Complex_nested_query_properly_binds_to_grandparent_when_parent_returns_scalar_result(async));

        AssertMql(
        );
    }

    public override async Task OrderBy_Dto_projection_skip_take(bool async)
    {
        await base.OrderBy_Dto_projection_skip_take(async);

        AssertMql(
            """
            Customers.{ "$sort" : { "_id" : 1 } }, { "$skip" : 5 }, { "$limit" : 10 }, { "$project" : { "Id" : "$_id", "_id" : 0 } }
            """);
    }

    public override async Task Join_take_count_works(bool async)
    {
        // The filtered inner side is carried in the $lookup sub-pipeline; the base test checks the rows.
        await base.Join_take_count_works(async);

        AssertMql(
            """
            Orders.{ "$lookup" : { "from" : "Customers", "localField" : "CustomerID", "foreignField" : "_id", "pipeline" : [{ "$match" : { "_id" : { "$eq" : "ALFKI" } } }], "as" : "_lookup_Customer" } }, { "$match" : { "_lookup_Customer.0" : { "$exists" : true } } }, { "$set" : { "_lookup_Customer" : { "$arrayElemAt" : ["$_lookup_Customer", 0] } } }, { "$match" : { "_id" : { "$gt" : 690, "$lt" : 710 } } }, { "$limit" : 5 }, { "$count" : "v" }
            """);
    }

    public override async Task OrderBy_empty_list_contains(bool async)
    {
        await base.OrderBy_empty_list_contains(async);

        AssertMql(
            """
            Customers.{ "$set" : { "__sort0" : { "$in" : ["$_id", { "$literal" : [] }] } } }, { "$sort" : { "__sort0" : 1 } }, { "$unset" : ["__sort0"] }
            """);
    }

    public override async Task OrderBy_empty_list_does_not_contains(bool async)
    {
        await base.OrderBy_empty_list_does_not_contains(async);

        AssertMql(
            """
            Customers.{ "$set" : { "__sort0" : { "$not" : [{ "$in" : ["$_id", { "$literal" : [] }] }] } } }, { "$sort" : { "__sort0" : 1 } }, { "$unset" : ["__sort0"] }
            """);
    }

    public override async Task Manual_expression_tree_typed_null_equality(bool async)
    {
        await base.Manual_expression_tree_typed_null_equality(async);
        AssertMql(
            """
            Orders.{ "$match" : { "_id" : { "$lt" : 10300 } } }, { "$lookup" : { "from" : "Customers", "localField" : "CustomerID", "foreignField" : "_id", "as" : "_lookup_Customer" } }, { "$set" : { "_lookup_Customer" : { "$arrayElemAt" : ["$_lookup_Customer", 0] } } }, { "$project" : { "_v" : "$_lookup_Customer.City", "_id" : 0 } }
            """);
    }

    public override async Task Let_subquery_with_multiple_occurrences(bool async)
    {
        await base.Let_subquery_with_multiple_occurrences(async);

        AssertMql(
            """
            Orders.{ "$lookup" : { "from" : "OrderDetails", "localField" : "_id", "foreignField" : "_id.OrderID", "pipeline" : [{ "$match" : { "Quantity" : { "$lt" : 10 } } }], "as" : "_lookup_OrderDetail__id_OrderID__id_f1" } }, { "$match" : { "_lookup_OrderDetail__id_OrderID__id_f1.0" : { "$exists" : true } } }, { "$project" : { "Count" : { "$size" : { "$ifNull" : ["$_lookup_OrderDetail__id_OrderID__id_f1", []] } }, "_id" : 0 } }
            """);
    }

    public override async Task Let_entity_equality_to_null(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.Let_entity_equality_to_null(async));

        AssertMql(
        );
    }

    public override async Task Let_entity_equality_to_other_entity(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.Let_entity_equality_to_other_entity(async));

        AssertMql(
        );
    }

    public override async Task Collection_navigation_equal_to_null_for_subquery(bool async)
    {
        await AssertNoMultiCollectionQuerySupport(() => base.Collection_navigation_equal_to_null_for_subquery(async));
    }

    public override async Task Dependent_to_principal_navigation_equal_to_null_for_subquery(bool async)
    {
        await AssertNoMultiCollectionQuerySupport(() => base.Dependent_to_principal_navigation_equal_to_null_for_subquery(async));
    }

    public override async Task Collection_navigation_equality_rewrite_for_subquery(bool async)
    {
        await AssertNoMultiCollectionQuerySupport(() => AssertQuery(
            async,
            ss => ss.Set<Customer>().Where(c => c.CustomerID.StartsWith("A")
                                                && ss.Set<Order>().Where(o => o.OrderID < 10300).OrderBy(o => o.OrderID)
                                                    .FirstOrDefault().OrderDetails
                                                == ss.Set<Order>().Where(o => o.OrderID > 10500).OrderBy(o => o.OrderID)
                                                    .FirstOrDefault().OrderDetails)));
    }

    public override async Task Inner_parameter_in_nested_lambdas_gets_preserved(bool async)
    {
        await AssertNoMultiCollectionQuerySupport(() => base.Inner_parameter_in_nested_lambdas_gets_preserved(async));
    }

    public override async Task Convert_to_nullable_on_nullable_value_is_ignored(bool async)
        => await base.Convert_to_nullable_on_nullable_value_is_ignored(async);

    public override async Task Navigation_inside_interpolated_string_is_expanded(bool async)
    {
        await AssertTranslationFailed(() =>
            base.Navigation_inside_interpolated_string_is_expanded(async));

        if (MongoSpecTestHelpers.IsNativeOnly)
        {
            AssertMql();
        }
        else
        {
            AssertMql(
                """
                Orders.
                """);
        }
    }

    public override async Task OrderBy_object_type_server_evals(bool async)
    {
        await base.OrderBy_object_type_server_evals(async);
        AssertMql(
            """
            Orders.{ "$lookup" : { "from" : "Customers", "localField" : "CustomerID", "foreignField" : "_id", "as" : "_lookup_Customer" } }, { "$set" : { "_lookup_Customer" : { "$arrayElemAt" : ["$_lookup_Customer", 0] } } }, { "$set" : { "__sort0" : "$_id", "__sort1" : "$OrderDate" } }, { "$sort" : { "__sort0" : 1, "__sort1" : 1, "_lookup_Customer._id" : 1, "_lookup_Customer.City" : 1 } }, { "$unset" : ["__sort0", "__sort1"] }, { "$skip" : 0 }, { "$limit" : 20 }
            """);
    }

    public override async Task AsQueryable_in_query_server_evals(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.AsQueryable_in_query_server_evals(async));

        AssertMql(
        );
    }

    public override async Task Projection_skip_collection_projection(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.Projection_skip_collection_projection(async));

        AssertMql(
        );
    }

    public override async Task Projection_take_collection_projection(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.Projection_take_collection_projection(async));

        AssertMql(
        );
    }

    public override async Task Projection_skip_take_collection_projection(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.Projection_skip_take_collection_projection(async));

        AssertMql(
        );
    }

    public override async Task Projection_skip_projection(bool async)
    {
        await base.Projection_skip_projection(async);
        AssertMql(
            """
            Orders.{ "$match" : { "_id" : { "$lt" : 10300 } } }, { "$sort" : { "_id" : 1 } }, { "$skip" : 5 }, { "$lookup" : { "from" : "Customers", "localField" : "CustomerID", "foreignField" : "_id", "as" : "_lookup_Customer" } }, { "$set" : { "_lookup_Customer" : { "$arrayElemAt" : ["$_lookup_Customer", 0] } } }, { "$project" : { "City" : "$_lookup_Customer.City", "_id" : 0 } }
            """);
    }

    public override async Task Projection_take_projection(bool async)
    {
        await base.Projection_take_projection(async);
        AssertMql(
            """
            Orders.{ "$match" : { "_id" : { "$lt" : 10300 } } }, { "$sort" : { "_id" : 1 } }, { "$limit" : 10 }, { "$lookup" : { "from" : "Customers", "localField" : "CustomerID", "foreignField" : "_id", "as" : "_lookup_Customer" } }, { "$set" : { "_lookup_Customer" : { "$arrayElemAt" : ["$_lookup_Customer", 0] } } }, { "$project" : { "City" : "$_lookup_Customer.City", "_id" : 0 } }
            """);
    }

    public override async Task Projection_skip_take_projection(bool async)
    {
        await base.Projection_skip_take_projection(async);
        AssertMql(
            """
            Orders.{ "$match" : { "_id" : { "$lt" : 10300 } } }, { "$sort" : { "_id" : 1 } }, { "$skip" : 5 }, { "$limit" : 10 }, { "$lookup" : { "from" : "Customers", "localField" : "CustomerID", "foreignField" : "_id", "as" : "_lookup_Customer" } }, { "$set" : { "_lookup_Customer" : { "$arrayElemAt" : ["$_lookup_Customer", 0] } } }, { "$project" : { "City" : "$_lookup_Customer.City", "_id" : 0 } }
            """);
    }

    public override async Task Collection_projection_skip(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.Collection_projection_skip(async));

        AssertMql(
        );
    }

    public override async Task Collection_projection_take(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.Collection_projection_take(async));

        AssertMql(
        );
    }

    public override async Task Collection_projection_skip_take(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.Collection_projection_skip_take(async));

        AssertMql(
        );
    }

    public override async Task Anonymous_projection_skip_empty_collection_FirstOrDefault(bool async)
    {
        // Fails: Subquery selection EF-X001
        await AssertTranslationFailed(() => base.Anonymous_projection_skip_empty_collection_FirstOrDefault(async));

        AssertMql(
        );
    }

    public override async Task Anonymous_projection_take_empty_collection_FirstOrDefault(bool async)
    {
        // Fails: Subquery selection EF-X001
        await AssertTranslationFailed(() => base.Anonymous_projection_take_empty_collection_FirstOrDefault(async));

        AssertMql(
        );
    }

    public override async Task Anonymous_projection_skip_take_empty_collection_FirstOrDefault(bool async)
    {
        // Fails: Subquery selection EF-X001
        await AssertTranslationFailed(() => base.Anonymous_projection_skip_take_empty_collection_FirstOrDefault(async));

        AssertMql(
        );
    }

    public override async Task Checked_context_with_arithmetic_does_not_fail(bool async)
    {
        await base.Checked_context_with_arithmetic_does_not_fail(async);

        AssertMql(
            """
            OrderDetails.{ "$match" : { "$and" : [{ "$expr" : { "$eq" : [{ "$add" : [{ "$toInt" : "$Quantity" }, 1] }, 5] } }, { "$expr" : { "$eq" : [{ "$subtract" : [{ "$toInt" : "$Quantity" }, 1] }, 3] } }, { "$expr" : { "$eq" : [{ "$multiply" : [{ "$toInt" : "$Quantity" }, 1] }, { "$toInt" : "$Quantity" }] } }] } }, { "$sort" : { "_id.OrderID" : 1 } }
            """);
    }

    public override async Task Checked_context_with_case_to_same_nullable_type_does_not_fail(bool isAsync)
    {
        await base.Checked_context_with_case_to_same_nullable_type_does_not_fail(isAsync);

        AssertMql(
            """
            OrderDetails.{ "$group" : { "_id" : null, "v" : { "$max" : "$Quantity" } } }
            """);
    }

    public override async Task Entity_equality_with_null_coalesce_client_side(bool async)
    {
        await base.Entity_equality_with_null_coalesce_client_side(async);

        AssertMql(
            """
            Customers.{ "$match" : { "_id" : { "$eq" : "ALFKI" } } }
            """);
    }

    public override async Task Entity_equality_contains_with_list_of_null(bool async)
    {
        await base.Entity_equality_contains_with_list_of_null(async);

        AssertMql(
            """
            Customers.{ "$match" : { "_id" : { "$in" : [null, "ALFKI"] } } }
            """);
    }

    public override async Task MemberInitExpression_NewExpression_is_funcletized_even_when_bindings_are_not_evaluatable(bool async)
    {
        await base.MemberInitExpression_NewExpression_is_funcletized_even_when_bindings_are_not_evaluatable(async);

        AssertMql(
            """
            Customers.{ "$match" : { "_id" : { "$regularExpression" : { "pattern" : "^A", "options" : "s" } } } }, { "$project" : { "CustomerID" : "$_id", "_id" : 0 } }
            """);
    }

#if !EF8
    public override async Task Funcletize_conditional_with_evaluatable_test(bool async)
    {
        await base.Funcletize_conditional_with_evaluatable_test(async);

        AssertMql(
            """
            Customers.{ "$match" : { } }
            """);
    }

#endif

    public override async Task Single_non_scalar_projection_after_skip_uses_join(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.Single_non_scalar_projection_after_skip_uses_join(async));

        AssertMql(
        );
    }

    public override async Task Select_distinct_Select_with_client_bindings(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.DTO_subquery_orderby(async));

        AssertMql(
        );
    }

    public override async Task ToList_over_string(bool async)
    {
        await base.ToList_over_string(async);

        AssertMql(
            """
            Customers.{ "$sort" : { "_id" : 1 } }, { "$project" : { "Property" : "$City", "_id" : 0 } }
            """);
    }

    public override async Task ToArray_over_string(bool async)
    {
        await base.ToArray_over_string(async);

        AssertMql(
            """
            Customers.{ "$sort" : { "_id" : 1 } }, { "$project" : { "Property" : "$City", "_id" : 0 } }
            """);
    }

    public override async Task AsEnumerable_over_string(bool async)
    {
        await base.AsEnumerable_over_string(async);

        AssertMql(
            """
            Customers.{ "$sort" : { "_id" : 1 } }, { "$project" : { "Property" : "$City", "_id" : 0 } }
            """);
    }

    public override async Task
        Pending_selector_in_cardinality_reducing_method_is_applied_before_expanding_collection_navigation_member(
            bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() =>
            base.Pending_selector_in_cardinality_reducing_method_is_applied_before_expanding_collection_navigation_member(async));

        AssertMql();
    }

    public override async Task Distinct_followed_by_ordering_on_condition(bool async)
    {
        await base.Distinct_followed_by_ordering_on_condition(async);

        AssertMql(
            """
            Customers.{ "$match" : { "$and" : [{ "_id" : { "$ne" : "VAFFE" } }, { "_id" : { "$ne" : "DRACD" } }] } }, { "$group" : { "_id" : { "City" : { "$ifNull" : ["$City", null] } } } }, { "$project" : { "City" : "$_id.City", "_id" : 0 } }, { "$set" : { "__sort0" : { "$cond" : { "if" : { "$eq" : [{ "$ifNull" : [{ "$literal" : "c" }, null] }, null] }, "then" : null, "else" : { "$indexOfCP" : ["$City", { "$literal" : "c" }] } } } } }, { "$sort" : { "__sort0" : 1, "City" : 1 } }, { "$unset" : ["__sort0"] }, { "$limit" : 5 }
            """);
    }

    public override async Task DefaultIfEmpty_Sum_over_collection_navigation(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.DefaultIfEmpty_Sum_over_collection_navigation(async));

        AssertMql(
        );
    }

    public override async Task Entity_equality_on_subquery_with_null_check(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.Entity_equality_on_subquery_with_null_check(async));

        AssertMql(
        );
    }

    public override async Task FirstOrDefault_with_predicate_nested(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.DTO_subquery_orderby(async));

        AssertMql(
        );
    }

    public override async Task First_on_collection_in_projection(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.DTO_subquery_orderby(async));

        AssertMql(
        );
    }

    public override async Task SelectMany_correlated_subquery_hard(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.DTO_subquery_orderby(async));

        AssertMql(
        );
    }

    public override async Task Skip_0_Take_0_works_when_parameter(bool async)
    {
        await base.Skip_0_Take_0_works_when_parameter(async);

        AssertMql(
            """
            Customers.{ "$sort" : { "_id" : 1 } }, { "$skip" : 0 }, { "$match" : { "_id" : { "$type" : -1 } } }
            """,
            //
            """
            Customers.{ "$sort" : { "_id" : 1 } }, { "$skip" : 1 }, { "$limit" : 1 }
            """);
    }

    public override async Task Skip_0_Take_0_works_when_constant(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.Skip_0_Take_0_works_when_constant(async));

        AssertMql(
        );
    }

#if EF9
    public override async Task Skip_1_Take_0_works_when_constant(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.Skip_1_Take_0_works_when_constant(async));

        AssertMql(
);
    }

    public override async Task Take_0_works_when_constant(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.Take_0_works_when_constant(async));

        AssertMql(
);
    }

#endif

    public override async Task Correlated_collection_with_distinct_without_default_identifiers_projecting_columns(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() =>
            base.Correlated_collection_with_distinct_without_default_identifiers_projecting_columns(async));

        AssertMql(
        );
    }

    public override async Task
        Correlated_collection_with_distinct_without_default_identifiers_projecting_columns_with_navigation(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() =>
            base.Correlated_collection_with_distinct_without_default_identifiers_projecting_columns_with_navigation(async));

        AssertMql(
        );
    }

    public override async Task Select_nested_collection_with_distinct(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.DTO_subquery_orderby(async));

        AssertMql(
        );
    }

    public override async Task SelectMany_primitive_select_subquery(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.SelectMany_primitive_select_subquery(async));

        AssertMql(
            """
            Employees.{ "$limit" : 1 }
            """);
    }

    public override async Task Throws_on_concurrent_query_first(bool async)
    {
        // The blocking query (Customers.Select(c => Process(c, ...))) runs natively, and the native path's
        // per-row concurrency-detector guard (QueryingEnumerable) holds during Process(), so the concurrent
        // second query throws ConcurrentMethodInvocation.
        await base.Throws_on_concurrent_query_first(async);

        if (MongoSpecTestHelpers.IsNativeOnly)
        {
            AssertMql(
                """
                Customers.
                """);
        }
        else
        {
            AssertMql(
                """
                Customers.
                """);
        }
    }

    public override async Task Non_nullable_property_through_optional_navigation(bool async)
    {
        // Upstream asserts InvalidOperationException "Nullable object must have a value.", EF relational's answer for
        // the customers with a null Region. The native pipeline renders a null-safe $strLenCP, reads it as int? and
        // throws exactly that, in every query provider that runs natively.
        try
        {
            await base.Non_nullable_property_through_optional_navigation(async);
        }
        catch (EqualException e) when (e.Message.Contains("Cannot read the Value property"))
        {
            // .NET 11 reworded the message that upstream asserts verbatim; the exception is the same.
        }

        AssertMql(
            """
            Customers.{ "$project" : { "Length" : { "$cond" : { "if" : { "$eq" : [{ "$ifNull" : ["$Region", null] }, null] }, "then" : null, "else" : { "$strLenCP" : "$Region" } } }, "_id" : 0 } }
            """);
    }

    public override async Task OrderByDescending(bool async)
    {
        await base.OrderByDescending(async);

        AssertMql(
            """
            Customers.{ "$sort" : { "_id" : -1 } }, { "$project" : { "City" : "$City", "_id" : 0 } }
            """);
    }

    public override async Task Take_Distinct(bool async)
    {
        await base.Take_Distinct(async);

        AssertMql(
            """
            Orders.{ "$sort" : { "_id" : 1 } }, { "$limit" : 5 }, { "$group" : { "_id" : "$$ROOT" } }, { "$replaceRoot" : { "newRoot" : "$_id" } }
            """);
    }

    public override async Task Perform_identity_resolution_reuses_same_instances(bool async, bool useAsTracking)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.Perform_identity_resolution_reuses_same_instances(async, useAsTracking));

        AssertMql(
        );
    }

    public override async Task Context_based_client_method(bool async)
    {
        await base.Context_based_client_method(async);

        AssertMql(
            """
            Customers.
            """,
            //
            """
            Customers.
            """);
    }

    public override async Task Select_nested_collection_in_anonymous_type(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.DTO_subquery_orderby(async));

        AssertMql(
        );
    }

    public override async Task OrderBy_Select(bool async)
    {
        await base.OrderBy_Select(async);

        AssertMql(
            """
            Customers.{ "$sort" : { "_id" : 1 } }, { "$project" : { "ContactName" : "$ContactName", "_id" : 0 } }
            """);
    }

    public override async Task OrderBy_ThenBy_predicate(bool async)
    {
        await base.OrderBy_ThenBy_predicate(async);

        AssertMql(
            """
            Customers.{ "$match" : { "City" : { "$eq" : "London" } } }, { "$sort" : { "City" : 1, "_id" : 1 } }
            """);
    }

    public override async Task Query_when_evaluatable_queryable_method_call_with_repository(bool async)
    {
        await AssertNoMultiCollectionQuerySupport(() => base.Query_when_evaluatable_queryable_method_call_with_repository(async));
    }

    public override async Task Max_on_empty_sequence_throws(bool async)
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => base.Max_on_empty_sequence_throws(async));

        AssertMql(
            """
            Customers.{ "$lookup" : { "from" : "Orders", "localField" : "_id", "foreignField" : "CustomerID", "as" : "_lookup_Orders" } }, { "$project" : { "Max" : { "$max" : "$_lookup_Orders._id" }, "_id" : 0 } }
            """);
    }

    public override async Task OrderBy_Join(bool async)
    {
        // Fails: Join/GroupJoin inner sub-query (filtered/ordered) not supported EF-X022
        await AssertTranslationFailed(() =>
            base.OrderBy_Join(async));

        if (MongoSpecTestHelpers.IsNativeOnly)
        {
            AssertMql();
        }
        else
        {
            AssertMql(
                """
                Customers.
                """);
        }
    }

    public override async Task Where_Property_shadow_closure(bool async)
    {
        await base.Where_Property_shadow_closure(async);

        AssertMql(
            """
            Employees.{ "$match" : { "Title" : { "$eq" : "Sales Representative" } } }
            """,
            //
            """
            Employees.{ "$match" : { "FirstName" : { "$eq" : "Steven" } } }
            """);
    }

    public override async Task SelectMany_customer_orders(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.DTO_subquery_orderby(async));

        AssertMql(
        );
    }

    public override async Task Throws_on_concurrent_query_list(bool async)
    {
        // See Throws_on_concurrent_query_first.
        await base.Throws_on_concurrent_query_list(async);

        if (MongoSpecTestHelpers.IsNativeOnly)
        {
            AssertMql(
                """
                Customers.
                """);
        }
        else
        {
            AssertMql(
                """
                Customers.
                """);
        }
    }

    public override async Task Select_Property_when_shadow(bool async)
    {
        await base.Select_Property_when_shadow(async);

        AssertMql(
            """
            Employees.{ "$project" : { "Title" : "$Title", "_id" : 0 } }
            """);
    }

    public override async Task Select_Property_when_non_shadow(bool async)
    {
        await base.Select_Property_when_non_shadow(async);

        AssertMql(
            """
            Orders.{ "$project" : { "_id" : "$_id" } }
            """);
    }

    public override async Task OrderByDescending_ThenBy(bool async)
    {
        await base.OrderByDescending_ThenBy(async);

        AssertMql(
            """
            Customers.{ "$sort" : { "_id" : -1, "Country" : 1 } }, { "$project" : { "City" : "$City", "_id" : 0 } }
            """);
    }

    public override async Task SelectMany_correlated_subquery_simple(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.DTO_subquery_orderby(async));

        AssertMql(
        );
    }

    public override async Task Select_Property_when_shadow_unconstrained_generic_method(bool async)
    {
        await base.Select_Property_when_shadow_unconstrained_generic_method(async);

        AssertMql(
            """
            Employees.{ "$project" : { "Title" : "$Title", "_id" : 0 } }
            """);
    }

    public override async Task Where_Property_when_shadow(bool async)
    {
        await base.Where_Property_when_shadow(async);

        AssertMql(
            """
            Employees.{ "$match" : { "Title" : { "$eq" : "Sales Representative" } } }
            """);
    }

    public override async Task Where_Property_when_shadow_unconstrained_generic_method(bool async)
    {
        await base.Where_Property_when_shadow_unconstrained_generic_method(async);

        AssertMql(
            """
            Employees.{ "$match" : { "Title" : { "$eq" : "Sales Representative" } } }
            """);
    }

    public override async Task Perform_identity_resolution_reuses_same_instances_across_joins(bool async, bool useAsTracking)
    {
        // The base test only asserts identity resolution, never which rows come back, so it cannot see the inner
        // `OrderID < 10500` filter. The native pipeline carries it in the first $lookup's sub-pipeline (the baseline below);
        // driver-LINQ dropped it (M22). NativeJoinFilteredInnerTests asserts the rows.
        await base.Perform_identity_resolution_reuses_same_instances_across_joins(async, useAsTracking);
        AssertMql(
            """
            Customers.{ "$match" : { "_id" : { "$regularExpression" : { "pattern" : "^A", "options" : "s" } } } }, { "$lookup" : { "from" : "Orders", "localField" : "_id", "foreignField" : "CustomerID", "pipeline" : [{ "$match" : { "_id" : { "$lt" : 10500 } } }], "as" : "_lookup_Orders" } }, { "$unwind" : { "path" : "$_lookup_Orders", "preserveNullAndEmptyArrays" : false } }, { "$lookup" : { "from" : "Customers", "localField" : "_lookup_Orders.CustomerID", "foreignField" : "_id", "as" : "_lookup_Customer" } }, { "$set" : { "_lookup_Customer" : { "$arrayElemAt" : ["$_lookup_Customer", 0] } } }, { "$project" : { "c" : "$$ROOT", "_lookup_Orders" : "$_lookup_Orders", "_lookup_Customer" : "$_lookup_Customer", "_id" : 0 } }
            """);
    }

    public override async Task OrderBy_scalar_primitive(bool async)
    {
        await base.OrderBy_scalar_primitive(async);

        AssertMql(
            """
            Employees.{ "$sort" : { "_id" : 1 } }, { "$project" : { "_id" : "$_id" } }
            """);
    }

    public override async Task Where_Property_when_non_shadow(bool async)
    {
        await base.Where_Property_when_non_shadow(async);

        AssertMql(
            """
            Orders.{ "$match" : { "_id" : { "$eq" : 10248 } } }
            """);
    }

    public override async Task OrderByDescending_ThenByDescending(bool async)
    {
        await base.OrderByDescending_ThenByDescending(async);

        AssertMql(
            """
            Customers.{ "$sort" : { "_id" : -1, "Country" : -1 } }, { "$project" : { "City" : "$City", "_id" : 0 } }
            """);
    }

    public override async Task Load_should_track_results(bool async)
    {
        await base.Load_should_track_results(async);

        AssertMql(
            """
            Customers.
            """);
    }

    public override async Task SelectMany_nested_simple(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.SelectMany_nested_simple(async));

        AssertMql(
        );
    }

    public override async Task Null_parameter_name_works(bool async)
    {
        await base.Null_parameter_name_works(async);

        AssertMql(
            """
            Customers.{ "$match" : { "$expr" : { "$eq" : ["$$ROOT", null] } } }
            """);
    }

    public override async Task Where_subquery_expression(bool async)
    {
        await base.Where_subquery_expression(async);

        AssertMql(
            """
            Orders.{ "$limit" : 1 }
            """,
            //
            """
            Orders.{ "$match" : { "_id" : { "$eq" : 10248 } } }, { "$limit" : 1 }
            """,
            //
            """
            Orders.{ "$match" : { "$expr" : true } }
            """);
    }

    public override async Task Mixed_sync_async_in_query_cache()
    {
        await base.Mixed_sync_async_in_query_cache();

        AssertMql(
            """
            Customers.
            """,
            //
            """
            Customers.
            """);
    }

    public override async Task Select_expression_datetime_add_ticks(bool async)
    {
        await base.Select_expression_datetime_add_ticks(async);
        AssertMql(
            """
            Orders.{ "$match" : { "OrderDate" : { "$ne" : null } } }, { "$project" : { "OrderDate" : { "$dateAdd" : { "startDate" : "$OrderDate", "unit" : "millisecond", "amount" : 1.0 } }, "_id" : 0 } }
            """);
    }

    public override async Task Where_subquery_expression_same_parametername(bool async)
    {
        await base.Where_subquery_expression_same_parametername(async);

        AssertMql(
            """
            Orders.{ "$sort" : { "_id" : 1 } }, { "$limit" : 1 }
            """,
            //
            """
            Orders.{ "$lookup" : { "from" : "Orders", "localField" : "CustomerID", "foreignField" : "CustomerID", "pipeline" : [{ "$match" : { "_id" : { "$eq" : 10248 } } }], "as" : "_lookup_Order_CustomerID_CustomerID_f1" } }, { "$match" : { "_lookup_Order_CustomerID_CustomerID_f1.0" : { "$exists" : true } } }
            """);
    }

    public override async Task Cast_results_to_object(bool async)
    {
        await base.Cast_results_to_object(async);

        AssertMql(
            """
            Customers.
            """);
    }

    public override async Task Select_subquery_recursive_trivial(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.DTO_subquery_orderby(async));

        AssertMql(
        );
    }

    public override async Task SelectMany_primitive(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.SelectMany_primitive(async));

        AssertMql(
        );
    }

    public override async Task SelectMany_Joined(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.DTO_subquery_orderby(async));

        AssertMql(
        );
    }

    // ReSharper disable once RedundantOverriddenMember
    public override async Task ToListAsync_can_be_canceled()
        // May or may not generate Mql depending on when cancellation happens.
        => await base.ToListAsync_can_be_canceled();

    public override async Task OrderBy_ThenBy(bool async)
    {
        await base.OrderBy_ThenBy(async);

        AssertMql(
            """
            Customers.{ "$sort" : { "_id" : 1, "Country" : 1 } }, { "$project" : { "City" : "$City", "_id" : 0 } }
            """);
    }

    public override async Task Collection_projection_after_DefaultIfEmpty(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.Collection_projection_after_DefaultIfEmpty(async));

        AssertMql(
        );
    }

    public override async Task SelectMany_correlated_simple(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.DTO_subquery_orderby(async));

        AssertMql(
        );
    }

    public override void Query_composition_against_ienumerable_set()
    {
        base.Query_composition_against_ienumerable_set();

        AssertMql(
            """
            Orders.
            """);
    }

    public override async Task Using_static_string_Equals_with_StringComparison_throws_informative_error(bool async)
    {
        // Fails: Throws different exception, but still throws EF-X002
        await AssertTranslationFailed(() =>
            base.Using_static_string_Equals_with_StringComparison_throws_informative_error(async));

        if (MongoSpecTestHelpers.IsNativeOnly)
        {
            AssertMql();
        }
        else
        {
            AssertMql(
                """
                        Customers.
                        """);
        }
    }

    public override async Task Using_string_Equals_with_StringComparison_throws_informative_error(bool async)
    {
        // Fails: Throws different exception, but still throws EF-X002
        await AssertTranslationFailed(() =>
            base.Using_string_Equals_with_StringComparison_throws_informative_error(async));

        if (MongoSpecTestHelpers.IsNativeOnly)
        {
            AssertMql();
        }
        else
        {
            AssertMql(
                """
                        Customers.
                        """);
        }
    }

#if EF8 || EF9
    public override async Task Random_next_is_not_funcletized_1(bool async)
    {
        // EF-255: Random.Next has no per-row server-side equivalent; the driver would fold it into one constant,
        // so the provider throws instead of returning silently wrong rows.
        await Assert.ThrowsAsync<InvalidOperationException>(() => base.Random_next_is_not_funcletized_1(async));
    }

    public override async Task Random_next_is_not_funcletized_2(bool async)
    {
        // EF-255: Random.Next has no per-row server-side equivalent; the driver would fold it into one constant,
        // so the provider throws instead of returning silently wrong rows.
        await Assert.ThrowsAsync<InvalidOperationException>(() => base.Random_next_is_not_funcletized_2(async));
    }

    public override async Task Random_next_is_not_funcletized_3(bool async)
    {
        // EF-255: Random.Next has no per-row server-side equivalent; the driver would fold it into one constant,
        // so the provider throws instead of returning silently wrong rows.
        await Assert.ThrowsAsync<InvalidOperationException>(() => base.Random_next_is_not_funcletized_3(async));
    }

    public override async Task Random_next_is_not_funcletized_4(bool async)
    {
        // EF-255: Random.Next has no per-row server-side equivalent; the driver would fold it into one constant,
        // so the provider throws instead of returning silently wrong rows.
        await Assert.ThrowsAsync<InvalidOperationException>(() => base.Random_next_is_not_funcletized_4(async));
    }

    public override async Task Random_next_is_not_funcletized_5(bool async)
    {
        // EF-255: Random.Next has no per-row server-side equivalent; the driver would fold it into one constant,
        // so the provider throws instead of returning silently wrong rows.
        await Assert.ThrowsAsync<InvalidOperationException>(() => base.Random_next_is_not_funcletized_5(async));
    }

    public override async Task Random_next_is_not_funcletized_6(bool async)
    {
        // EF-255: Random.Next has no per-row server-side equivalent; the driver would fold it into one constant,
        // so the provider throws instead of returning silently wrong rows.
        await Assert.ThrowsAsync<InvalidOperationException>(() => base.Random_next_is_not_funcletized_6(async));
    }

#endif

    public override async Task SelectMany_after_client_method(bool async)
    {
        await base.SelectMany_after_client_method(async);

        AssertMql(
        );
    }

    private static string ClientOrderBy(Customer c)
        => c.CustomerID;

    public override async Task Client_OrderBy_GroupBy_Group_ordering_works(bool async)
    {
        // Fails: GroupBy issue EF-149
        // The native GroupBy path throws a different translation failure than the base test's
        // CoreStrings.TranslationFailed, so assert it leniently.
        await AssertTranslationFailed(
            () => AssertQuery(
                async,
                ss => from o in ss.Set<Order>()
                      orderby ClientEvalSelector(o)
                      group o by o.CustomerID
                      into g
                      orderby g.Key
                      select g.OrderByDescending(x => x.OrderID).ToList(),
                assertOrder: true));

        AssertMql();
    }

    public override async Task Client_code_using_instance_method_throws(bool async)
    {
        Assert.Equal(
            CoreStrings.ClientProjectionCapturingConstantInMethodInstance(
                "MongoDB.EntityFrameworkCore.SpecificationTests.Query.NorthwindMiscellaneousQueryMongoTest",
                "InstanceMethod"),
            (await Assert.ThrowsAsync<InvalidOperationException>(() => base.Client_code_using_instance_method_throws(async)))
            .Message);
    }

    public override async Task Client_code_using_instance_in_static_method(bool async)
    {
        Assert.Equal(
            CoreStrings.ClientProjectionCapturingConstantInMethodArgument(
                "MongoDB.EntityFrameworkCore.SpecificationTests.Query.NorthwindMiscellaneousQueryMongoTest",
                "StaticMethod"),
            (await Assert.ThrowsAsync<InvalidOperationException>(() => base.Client_code_using_instance_in_static_method(async)))
            .Message);
    }

    public override async Task Client_code_using_instance_in_anonymous_type(bool async)
    {
        Assert.Equal(
            CoreStrings.ClientProjectionCapturingConstantInTree(
                "MongoDB.EntityFrameworkCore.SpecificationTests.Query.NorthwindMiscellaneousQueryMongoTest"),
            (await Assert.ThrowsAsync<InvalidOperationException>(() => base.Client_code_using_instance_in_anonymous_type(async)))
            .Message);
    }

    public override async Task Client_code_unknown_method(bool async)
    {
        // Fails: Not throwing expected translation failed exception from EF, but still throws EF-X002
        await AssertTranslationFailed(() =>
            base.Client_code_unknown_method(async));

        if (MongoSpecTestHelpers.IsNativeOnly)
        {
            AssertMql();
        }
        else
        {
            AssertMql(
                """
                        Customers.
                        """);
        }
    }

    public override async Task String_include_on_incorrect_property_throws(bool async)
    {
        await base.String_include_on_incorrect_property_throws(async);

        AssertMql();
    }

    public override async Task SkipWhile_throws_meaningful_exception(bool async)
    {
        await base.SkipWhile_throws_meaningful_exception(async);

        AssertMql(
        );
    }

    public override async Task ToListAsync_with_canceled_token()
    {
        await base.ToListAsync_with_canceled_token();

        AssertMql();
    }

    public override async Task Mixed_sync_async_query()
    {
        await base.Mixed_sync_async_query();

        AssertMql(
        );
    }

    public override async Task Parameter_extraction_can_throw_exception_from_user_code(bool async)
    {
        await base.Parameter_extraction_can_throw_exception_from_user_code(async);

        AssertMql();
    }

    public override async Task Parameter_extraction_can_throw_exception_from_user_code_2(bool async)
    {
        await base.Parameter_extraction_can_throw_exception_from_user_code_2(async);

        AssertMql();
    }

    public override async Task Where_query_composition3(bool async)
    {
        // Fails: Not throwing expected translation failed exception from EF, but still throws EF-X002
        await Assert.ThrowsAsync<ThrowsException>(() =>
            base.Where_query_composition3(async));

        if (MongoSpecTestHelpers.IsNativeOnly)
        {
            AssertMql();
        }
        else
        {
            AssertMql(
                """
                        Customers.
                        """);
        }
    }

    public override async Task Where_query_composition4(bool async)
    {
        // Fails: Not throwing expected translation failed exception from EF, but still throws EF-X002
        await Assert.ThrowsAsync<ThrowsException>(() =>
            base.Where_query_composition4(async));

        if (MongoSpecTestHelpers.IsNativeOnly)
        {
            AssertMql();
        }
        else
        {
            AssertMql(
                """
                        Customers.
                        """);
        }
    }

    public override async Task Where_query_composition5(bool async)
    {
        // Fails: Not throwing expected translation failed exception from EF, but still throws. EF-X002
        await Assert.ThrowsAsync<ThrowsException>(() =>
            base.Where_query_composition5(async));

        if (MongoSpecTestHelpers.IsNativeOnly)
        {
            AssertMql();
        }
        else
        {
            AssertMql(
                """
                        Customers.
                        """);
        }
    }

    public override async Task Where_query_composition6(bool async)
    {
        // Fails: Not throwing expected translation failed exception from EF, but still throws. EF-X002
        await Assert.ThrowsAsync<ThrowsException>(() =>
            base.Where_query_composition6(async));

        if (MongoSpecTestHelpers.IsNativeOnly)
        {
            AssertMql();
        }
        else
        {
            AssertMql(
                """
                        Customers.
                        """);
        }
    }

    public override async Task SelectMany_mixed(bool async)
    {
        await base.SelectMany_mixed(async);

        AssertMql();
    }

#if !EF8 && !EF9
    public override async Task DefaultIfEmpty_top_level_arg(bool async)
    {
        await base.DefaultIfEmpty_top_level_arg(async);

        AssertMql();
    }

    public override async Task DefaultIfEmpty_top_level_arg_followed_by_projecting_constant(bool async)
    {
        await base.DefaultIfEmpty_top_level_arg_followed_by_projecting_constant(async);

        AssertMql();
    }

    public override async Task Captured_variable_from_switch_case_pattern_matching(bool async)
    {
        await base.Captured_variable_from_switch_case_pattern_matching(async);

        AssertMql(
            """
            Customers.{ "$match" : { "_id" : { "$eq" : "ALFKI" } } }
            """);
    }

#else
    public override async Task Default_if_empty_top_level_arg(bool async)
    {
        await base.Default_if_empty_top_level_arg(async);

        AssertMql();
    }

    public override async Task Default_if_empty_top_level_arg_followed_by_projecting_constant(bool async)
    {
        await base.Default_if_empty_top_level_arg_followed_by_projecting_constant(async);

        AssertMql();
    }

#endif

    public override async Task OrderBy_client_mixed(bool async)
    {
        // Fails: Not throwing expected translation failed exception from EF, but still throws. EF-X002
        await Assert.ThrowsAsync<ThrowsException>(() =>
            base.OrderBy_client_mixed(async));

        if (MongoSpecTestHelpers.IsNativeOnly)
        {
            AssertMql();
        }
        else
        {
            AssertMql(
                """
                        Customers.
                        """);
        }
    }

    public override async Task OrderBy_multiple_queries(bool async)
    {
        // Fails: Multiple query roots issue EF-220
        await Assert.ThrowsAnyAsync<Exception>(() => base.OrderBy_multiple_queries(async));

        if (MongoSpecTestHelpers.IsNativeOnly)
        {
            AssertMql();
        }
        else
        {
            AssertMql(
                """
                Customers.
                """);
        }
    }

    public override void Can_cast_CreateQuery_result_to_IQueryable_T_bug_1730()
    {
        base.Can_cast_CreateQuery_result_to_IQueryable_T_bug_1730();

        AssertMql();
    }

#if EF9
    public override async Task IQueryable_captured_variable()
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertNoMultiCollectionQuerySupport(() => base.IQueryable_captured_variable());
    }

#endif

    public override async Task Multiple_context_instances(bool async)
    {
        await base.Multiple_context_instances(async);

        AssertMql();
    }

    public override async Task Multiple_context_instances_2(bool async)
    {
        await base.Multiple_context_instances_2(async);

        AssertMql();
    }

    public override async Task Multiple_context_instances_set(bool async)
    {
        await base.Multiple_context_instances_set(async);
        AssertMql(
        );
    }

    public override async Task Multiple_context_instances_parameter(bool async)
    {
        await base.Multiple_context_instances_parameter(async);

        AssertMql();
    }

    public override async Task Entity_equality_through_subquery_composite_key(bool async)
    {
        await base.Multiple_context_instances_parameter(async);

        AssertMql();
    }

    public override async Task Queryable_reprojection(bool async)
    {
        // Fails: Not throwing expected translation failed exception from EF, but still throws. EF-X002
        await Assert.ThrowsAsync<ThrowsException>(() =>
            base.Queryable_reprojection(async));

        if (MongoSpecTestHelpers.IsNativeOnly)
        {
            AssertMql();
        }
        else
        {
            AssertMql(
                """
                        Customers.
                        """);
        }
    }

    public override async Task All_client(bool async)
    {
        // Fails: Not throwing expected translation failed exception from EF, but still throws. EF-X002
        await Assert.ThrowsAsync<ThrowsException>(() =>
            base.All_client(async));
        if (MongoSpecTestHelpers.IsNativeOnly)
        {
            AssertMql();
        }
        else
        {
            AssertMql(
                """
                        Customers.
                        """);
        }
    }

    public override async Task All_client_and_server_top_level(bool async)
    {
        // Fails: Not throwing expected translation failed exception from EF, but still throws. EF-X002
        await Assert.ThrowsAsync<ThrowsException>(() =>
            base.All_client_and_server_top_level(async));

        if (MongoSpecTestHelpers.IsNativeOnly)
        {
            AssertMql();
        }
        else
        {
            AssertMql(
                """
                        Customers.
                        """);
        }
    }

    public override async Task All_client_or_server_top_level(bool async)
    {
        // Fails: Not throwing expected translation failed exception from EF, but still throws. EF-X002
        await Assert.ThrowsAsync<ThrowsException>(() =>
            base.All_client_or_server_top_level(async));

        if (MongoSpecTestHelpers.IsNativeOnly)
        {
            AssertMql();
        }
        else
        {
            AssertMql(
                """
                        Customers.
                        """);
        }
    }

    public override async Task First_client_predicate(bool async)
    {
        // Fails: Not throwing expected translation failed exception from EF, but still throws EF-X002
        await Assert.ThrowsAsync<ThrowsException>(() =>
            base.First_client_predicate(async));

        if (MongoSpecTestHelpers.IsNativeOnly)
        {
            AssertMql();
        }
        else
        {
            AssertMql(
                """
                        Customers.
                        """);
        }
    }

    public override async Task Select_correlated_subquery_filtered_returning_queryable_throws(bool async)
    {
        await base.Select_correlated_subquery_filtered_returning_queryable_throws(async);

        AssertMql();
    }

    public override async Task Select_correlated_subquery_ordered_returning_queryable_throws(bool async)
    {
        await base.Select_correlated_subquery_ordered_returning_queryable_throws(async);

        AssertMql();
    }

    public override async Task Select_correlated_subquery_ordered_returning_queryable_in_DTO_throws(bool async)
    {
        await base.Select_correlated_subquery_ordered_returning_queryable_in_DTO_throws(async);

        AssertMql();
    }

    public override async Task Select_nested_collection_in_anonymous_type_returning_ordered_queryable(bool async)
    {
        await base.Select_nested_collection_in_anonymous_type_returning_ordered_queryable(async);

        AssertMql();
    }

    public override async Task Select_subquery_recursive_trivial_returning_queryable(bool async)
    {
        await base.Select_subquery_recursive_trivial_returning_queryable(async);

        AssertMql();
    }

    public override async Task EF_Property_include_on_incorrect_property_throws(bool async)
    {
        await base.EF_Property_include_on_incorrect_property_throws(async);

        AssertMql();
    }

    public override async Task Collection_navigation_equal_to_null_for_subquery_using_ElementAtOrDefault_constant_zero(bool async)
    {
        await AssertNoMultiCollectionQuerySupport(() =>
            base.Collection_navigation_equal_to_null_for_subquery_using_ElementAtOrDefault_constant_zero(async));
    }

    public override async Task Collection_navigation_equal_to_null_for_subquery_using_ElementAtOrDefault_constant_one(bool async)
    {
        await AssertNoMultiCollectionQuerySupport(() =>
            base.Collection_navigation_equal_to_null_for_subquery_using_ElementAtOrDefault_constant_one(async));
    }

    public override async Task Collection_navigation_equal_to_null_for_subquery_using_ElementAtOrDefault_parameter(bool async)
    {
        await AssertNoMultiCollectionQuerySupport(() =>
            base.Collection_navigation_equal_to_null_for_subquery_using_ElementAtOrDefault_parameter(async));
    }

    public override async Task Subquery_with_navigation_inside_inline_collection(bool async)
    {
        await AssertNoMultiCollectionQuerySupport(() => base.Subquery_with_navigation_inside_inline_collection(async));
    }

    public override async Task Parameter_collection_Contains_with_projection_and_ordering(bool async)
    {
        // Fails: Subquery selection EF-X001
        await AssertTranslationFailed(() => base.Parameter_collection_Contains_with_projection_and_ordering(async));
    }

    public override async Task Contains_over_concatenated_columns_with_different_sizes(bool async)
    {
        await base.Contains_over_concatenated_columns_with_different_sizes(async);

        AssertMql(
            """
            Customers.{ "$match" : { "$expr" : { "$in" : [{ "$concat" : [{ "$ifNull" : ["$_id", ""] }, { "$ifNull" : ["$CompanyName", ""] }] }, { "$literal" : ["ALFKIAlfreds Futterkiste", "ANATRAna Trujillo Emparedados y helados"] }] } } }
            """);
    }

    public override async Task Contains_over_concatenated_column_and_constant(bool async)
    {
        await base.Contains_over_concatenated_column_and_constant(async);

        AssertMql(
            """
            Customers.{ "$match" : { "$expr" : { "$in" : [{ "$concat" : [{ "$ifNull" : ["$_id", ""] }, { "$literal" : "SomeConstant" }] }, { "$literal" : ["ALFKISomeConstant", "ANATRSomeConstant", "ALFKIX"] }] } } }
            """);
    }

    public override async Task Contains_over_concatenated_columns_both_fixed_length(bool async)
    {
        await base.Contains_over_concatenated_columns_both_fixed_length(async);

        AssertMql(
            """
            Orders.{ "$lookup" : { "from" : "Customers", "localField" : "CustomerID", "foreignField" : "_id", "as" : "_lookup_Customer" } }, { "$set" : { "_lookup_Customer" : { "$arrayElemAt" : ["$_lookup_Customer", 0] } } }, { "$match" : { "$expr" : { "$in" : [{ "$concat" : [{ "$ifNull" : ["$CustomerID", ""] }, { "$ifNull" : ["$_lookup_Customer._id", ""] }] }, { "$literal" : ["ALFKIALFKI", "ALFKI", "ANATRAna Trujillo Emparedados y helados", "ANATRANATR"] }] } } }
            """);
    }

    public override async Task Contains_over_concatenated_column_and_parameter(bool async)
    {
        await base.Contains_over_concatenated_column_and_parameter(async);

        AssertMql(
            """
            Customers.{ "$match" : { "$expr" : { "$in" : [{ "$concat" : [{ "$ifNull" : ["$_id", ""] }, { "$ifNull" : [{ "$literal" : "SomeVariable" }, ""] }] }, { "$literal" : ["ALFKISomeVariable", "ANATRSomeVariable", "ALFKIX"] }] } } }
            """);
    }

    public override async Task Contains_over_concatenated_parameter_and_constant(bool async)
    {
        await base.Contains_over_concatenated_parameter_and_constant(async);

        AssertMql(
            """
            Customers.{ "$match" : { "$expr" : true } }
            """);
    }

#if EF9
    public override async Task Compiler_generated_local_closure_produces_valid_parameter_name(bool async)
    {
        await base.Compiler_generated_local_closure_produces_valid_parameter_name(async);

        AssertMql(
            """
            Customers.{ "$match" : { "_id" : { "$eq" : "ALFKI" }, "City" : { "$eq" : "Berlin" } } }
            """);
    }

    public override async Task Static_member_access_gets_parameterized_within_larger_evaluatable(bool async)
    {
        await base.Static_member_access_gets_parameterized_within_larger_evaluatable(async);

        AssertMql(
            """
            Customers.{ "$match" : { "_id" : { "$eq" : "ALFKI" } } }
            """);
    }

    public override async Task Select_Order(bool async)
    {
        await base.Select_Order(async);

        AssertMql(
            """
            Customers.{ "$sort" : { "_id" : 1 } }, { "$project" : { "_id" : "$_id" } }
            """);
    }

    public override async Task Select_OrderDescending(bool async)
    {
        await base.Select_OrderDescending(async);

        AssertMql(
            """
            Customers.{ "$sort" : { "_id" : -1 } }, { "$project" : { "_id" : "$_id" } }
            """);
    }

    public override async Task Where_Order_First(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertNoMultiCollectionQuerySupport(() => base.Where_Order_First(async));
    }

    public override async Task Column_access_inside_subquery_predicate(bool async)
    {
        await AssertNoMultiCollectionQuerySupport(() => base.Column_access_inside_subquery_predicate(async));
    }

    public override async Task Cast_to_object_over_parameter_directly_in_lambda(bool async)
    {
        await base.Cast_to_object_over_parameter_directly_in_lambda(async);

        AssertMql(
            """
            Orders.{ "$set" : { "__sort0" : { "$literal" : 8 } } }, { "$sort" : { "__sort0" : 1 } }, { "$unset" : ["__sort0"] }
            """);
    }

#endif

    private TestServer TestServer
        => ((MongoTestStore)Fixture.TestStore).TestServer;

    private void AssertMql(params string[] expected)
        => Fixture.TestMqlLoggerFactory.AssertBaseline(expected);

    protected override void ClearLog()
        => Fixture.TestMqlLoggerFactory.Clear();

    // Fails: Cross-document navigation access issue EF-216
    private static Task AssertNoMultiCollectionQuerySupport(Func<Task> query)
        => MongoSpecTestHelpers.AssertNoMultiCollectionQuerySupportAsync(query);

    // An unsupported GroupBy/aggregate shape must fail as a translation failure: NativeTranslationNotSupportedException
    // under NativeOnly, or an EF InvalidOperationException / driver translation exception under Native, depending
    // on how far the fallback gets. Data-assertion failures are not accepted, so wrong-data regressions stay red.
    protected new static Task AssertTranslationFailed(Func<Task> query)
        => MongoSpecTestHelpers.AssertNativeTranslationFailedAsync(query);
}
