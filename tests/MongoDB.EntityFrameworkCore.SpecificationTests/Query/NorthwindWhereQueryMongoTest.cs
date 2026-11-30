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

using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.TestModels.Northwind;
using Microsoft.EntityFrameworkCore.TestUtilities;
using MongoDB.Driver.Linq;
#if !EF11
using Xunit.Abstractions;
#endif
using Xunit.Sdk;

namespace MongoDB.EntityFrameworkCore.SpecificationTests.Query;

public class NorthwindWhereQueryMongoTest : NorthwindWhereQueryTestBase<NorthwindQueryMongoFixture<NoopModelCustomizer>>
{
    public NorthwindWhereQueryMongoTest(
        NorthwindQueryMongoFixture<NoopModelCustomizer> fixture,
        ITestOutputHelper testOutputHelper)
        : base(fixture)
    {
        ClearLog();
    }

    [ConditionalFact]
    public virtual void Check_all_tests_overridden()
        => TestHelpers.AssertAllMethodsOverridden(GetType());

#if !EF8 && !EF9

    public override async Task Where_ternary_boolean_condition_negated(bool async)
    {
        await base.Where_ternary_boolean_condition_negated(async);

        AssertMql(
            """
Products.{ "$match" : { "$expr" : { "$not" : [{ "$cond" : { "if" : { "$gte" : ["$UnitsInStock", 20] }, "then" : { "$literal" : false }, "else" : { "$literal" : true } } }] } } }
""");
    }

    public override async Task Two_parameters_with_same_name_get_uniquified(bool async)
    {
        await base.Two_parameters_with_same_name_get_uniquified(async);

        AssertMql(
            """
            Customers.{ "$match" : { "$or" : [{ "_id" : { "$eq" : "ANATR" } }, { "_id" : { "$eq" : "ALFKI" } }] } }
            """);
    }

    public override async Task Two_parameters_with_same_case_insensitive_name_get_uniquified(bool async)
    {
        await base.Two_parameters_with_same_case_insensitive_name_get_uniquified(async);

        AssertMql(
            """
            Customers.{ "$match" : { "$or" : [{ "_id" : { "$eq" : "ANATR" } }, { "_id" : { "$eq" : "ALFKI" } }] } }
            """);
    }

#endif

    public override async Task Where_simple(bool async)
    {
        await base.Where_simple(async);

        AssertMql(
            """
            Customers.{ "$match" : { "City" : { "$eq" : "London" } } }
            """);
    }

    public override async Task Where_as_queryable_expression(bool async)
    {
        // The aggregate or quantifier over the navigation collection reads a `$lookup` array; the base test checks the rows.
        await base.Where_as_queryable_expression(async);

        AssertMql(
            """
Customers.{ "$lookup" : { "from" : "Orders", "localField" : "_id", "foreignField" : "CustomerID", "as" : "_lookup_Orders" } }, { "$match" : { "_lookup_Orders" : { "$elemMatch" : { "CustomerID" : { "$eq" : "ALFKI" } } } } }
""");
    }

    public override async Task<string> Where_simple_closure(bool async)
    {
        var queryString = await base.Where_simple_closure(async);

        AssertMql(
            """
            Customers.{ "$match" : { "City" : { "$eq" : "London" } } }
            """);

        return queryString;
    }

    public override async Task Where_indexer_closure(bool async)
    {
        await base.Where_indexer_closure(async);

        AssertMql(
            """
            Customers.{ "$match" : { "City" : { "$eq" : "London" } } }
            """);
    }

    public override async Task Where_dictionary_key_access_closure(bool async)
    {
        await base.Where_dictionary_key_access_closure(async);

        AssertMql(
            """
            Customers.{ "$match" : { "City" : { "$eq" : "London" } } }
            """);
    }

    public override async Task Where_tuple_item_closure(bool async)
    {
        await base.Where_tuple_item_closure(async);

        AssertMql(
            """
            Customers.{ "$match" : { "City" : { "$eq" : "London" } } }
            """);
    }

    public override async Task Where_named_tuple_item_closure(bool async)
    {
        await base.Where_named_tuple_item_closure(async);

        AssertMql(
            """
            Customers.{ "$match" : { "City" : { "$eq" : "London" } } }
            """);
    }

    public override async Task Where_simple_closure_constant(bool async)
    {
        await base.Where_simple_closure_constant(async);

        AssertMql(
            """
            Customers.{ "$match" : { "$expr" : true } }
            """);
    }

    public override async Task Where_simple_closure_via_query_cache(bool async)
    {
        await base.Where_simple_closure_via_query_cache(async);

        AssertMql(
            """
            Customers.{ "$match" : { "City" : { "$eq" : "London" } } }
            """,
            //
            """
            Customers.{ "$match" : { "City" : { "$eq" : "Seattle" } } }
            """);
    }

    public override async Task Where_method_call_nullable_type_closure_via_query_cache(bool async)
    {
        await base.Where_method_call_nullable_type_closure_via_query_cache(async);

        AssertMql(
            """
Employees.{ "$match" : { "ReportsTo" : { "$eq" : 2 } } }
""",
            //
            """
Employees.{ "$match" : { "ReportsTo" : { "$eq" : 5 } } }
""");
    }

    public override async Task Where_method_call_nullable_type_reverse_closure_via_query_cache(bool async)
    {
        await base.Where_method_call_nullable_type_reverse_closure_via_query_cache(async);

        AssertMql(
            """
            Employees.{ "$match" : { "_id" : { "$gt" : 1 } } }
            """,
            //
            """
            Employees.{ "$match" : { "_id" : { "$gt" : 5 } } }
            """);
    }

    public override async Task Where_method_call_closure_via_query_cache(bool async)
    {
        await base.Where_method_call_closure_via_query_cache(async);

        AssertMql(
            """
            Customers.{ "$match" : { "City" : { "$eq" : "London" } } }
            """,
            //
            """
            Customers.{ "$match" : { "City" : { "$eq" : "Seattle" } } }
            """);
    }

    public override async Task Where_field_access_closure_via_query_cache(bool async)
    {
        await base.Where_field_access_closure_via_query_cache(async);

        AssertMql(
            """
            Customers.{ "$match" : { "City" : { "$eq" : "London" } } }
            """,
            //
            """
            Customers.{ "$match" : { "City" : { "$eq" : "Seattle" } } }
            """);
    }

    public override async Task Where_property_access_closure_via_query_cache(bool async)
    {
        await base.Where_property_access_closure_via_query_cache(async);

        AssertMql(
            """
            Customers.{ "$match" : { "City" : { "$eq" : "London" } } }
            """,
            //
            """
            Customers.{ "$match" : { "City" : { "$eq" : "Seattle" } } }
            """);
    }

    public override async Task Where_static_field_access_closure_via_query_cache(bool async)
    {
        await base.Where_static_field_access_closure_via_query_cache(async);

        AssertMql(
            """
            Customers.{ "$match" : { "City" : { "$eq" : "London" } } }
            """,
            //
            """
            Customers.{ "$match" : { "City" : { "$eq" : "Seattle" } } }
            """);
    }

    public override async Task Where_static_property_access_closure_via_query_cache(bool async)
    {
        await base.Where_static_property_access_closure_via_query_cache(async);

        AssertMql(
            """
            Customers.{ "$match" : { "City" : { "$eq" : "London" } } }
            """,
            //
            """
            Customers.{ "$match" : { "City" : { "$eq" : "Seattle" } } }
            """);
    }

    public override async Task Where_nested_field_access_closure_via_query_cache(bool async)
    {
        await base.Where_nested_field_access_closure_via_query_cache(async);

        AssertMql(
            """
            Customers.{ "$match" : { "City" : { "$eq" : "London" } } }
            """,
            //
            """
            Customers.{ "$match" : { "City" : { "$eq" : "Seattle" } } }
            """);
    }

    public override async Task Where_nested_property_access_closure_via_query_cache(bool async)
    {
        await base.Where_nested_property_access_closure_via_query_cache(async);

        AssertMql(
            """
            Customers.{ "$match" : { "City" : { "$eq" : "London" } } }
            """,
            //
            """
            Customers.{ "$match" : { "City" : { "$eq" : "Seattle" } } }
            """);
    }

    public override async Task Where_new_instance_field_access_query_cache(bool async)
    {
        await base.Where_new_instance_field_access_query_cache(async);

        AssertMql(
            """
            Customers.{ "$match" : { "City" : { "$eq" : "London" } } }
            """,
            //
            """
            Customers.{ "$match" : { "City" : { "$eq" : "Seattle" } } }
            """);
    }

    public override async Task Where_new_instance_field_access_closure_via_query_cache(bool async)
    {
        await base.Where_new_instance_field_access_closure_via_query_cache(async);

        AssertMql(
            """
            Customers.{ "$match" : { "City" : { "$eq" : "London" } } }
            """,
            //
            """
            Customers.{ "$match" : { "City" : { "$eq" : "Seattle" } } }
            """);
    }

    public override async Task Where_simple_closure_via_query_cache_nullable_type(bool async)
    {
        await base.Where_simple_closure_via_query_cache_nullable_type(async);

        AssertMql(
            """
Employees.{ "$match" : { "ReportsTo" : { "$eq" : 2 } } }
""",
            //
            """
Employees.{ "$match" : { "ReportsTo" : { "$eq" : 5 } } }
""",
            //
            """
Employees.{ "$match" : { "ReportsTo" : { "$eq" : null } } }
""");
    }

    public override async Task Where_simple_closure_via_query_cache_nullable_type_reverse(bool async)
    {
        await base.Where_simple_closure_via_query_cache_nullable_type_reverse(async);

        AssertMql(
            """
Employees.{ "$match" : { "ReportsTo" : { "$eq" : null } } }
""",
            //
            """
Employees.{ "$match" : { "ReportsTo" : { "$eq" : 5 } } }
""",
            //
            """
Employees.{ "$match" : { "ReportsTo" : { "$eq" : 2 } } }
""");
    }

    public override async Task Where_subquery_closure_via_query_cache(bool async)
    {
        await AssertNoMultiCollectionQuerySupport(() => base.Where_subquery_closure_via_query_cache(async));
    }

    public override async Task Where_simple_shadow(bool async)
    {
        await base.Where_simple_shadow(async);

        AssertMql(
            """
            Employees.{ "$match" : { "Title" : { "$eq" : "Sales Representative" } } }
            """);
    }

    public override async Task Where_simple_shadow_projection(bool async)
    {
        await base.Where_simple_shadow_projection(async);

        AssertMql(
            """
Employees.{ "$match" : { "Title" : { "$eq" : "Sales Representative" } } }, { "$project" : { "Title" : "$Title", "_id" : 0 } }
""");
    }

    public override async Task Where_simple_shadow_subquery(bool async)
    {
        await base.Where_simple_shadow_subquery(async);

        AssertMql(
            """
            Employees.{ "$sort" : { "_id" : 1 } }, { "$limit" : 5 }, { "$match" : { "Title" : { "$eq" : "Sales Representative" } } }
            """);
    }

    public override async Task Where_shadow_subquery_FirstOrDefault(bool async)
    {
        // Fails: Multiple query roots issue EF-220
        await AssertTranslationFailed(() =>
            base.Where_shadow_subquery_FirstOrDefault(async));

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

    public override async Task Where_client(bool async)
    {
        // Fails: Not throwing expected translation failed exception from EF. EF-X002
        await Assert.ThrowsAsync<ThrowsException>(() =>
            base.Where_client(async));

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

    public override async Task Where_subquery_correlated(bool async)
    {
        // Fails: Not throwing expected translation failed exception from EF. EF-X002
        await AssertTranslationFailed(() =>
            base.Where_subquery_correlated(async));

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

    public override async Task Where_subquery_correlated_client_eval(bool async)
    {
        // Fails: Not throwing expected translation failed exception from EF. EF-X002
        await Assert.ThrowsAsync<ThrowsException>(() => base.Where_subquery_correlated_client_eval(async));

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

    public override async Task Where_client_and_server_top_level(bool async)
    {
        // Fails: Not throwing expected translation failed exception from EF. EF-X002
        await Assert.ThrowsAsync<ThrowsException>(() =>
            base.Where_client_and_server_top_level(async));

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

    public override async Task Where_client_or_server_top_level(bool async)
    {
        // Fails: Not throwing expected translation failed exception from EF. EF-X002
        await Assert.ThrowsAsync<ThrowsException>(() =>
            base.Where_client_or_server_top_level(async));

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

    public override async Task Where_client_and_server_non_top_level(bool async)
    {
        // Fails: Not throwing expected translation failed exception from EF. EF-X002
        await Assert.ThrowsAsync<ThrowsException>(() =>
            base.Where_client_and_server_non_top_level(async));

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

    public override async Task Where_client_deep_inside_predicate_and_server_top_level(bool async)
    {
        // Fails: Not throwing expected translation failed exception from EF. EF-X002
        await Assert.ThrowsAsync<ThrowsException>(() =>
            base.Where_client_deep_inside_predicate_and_server_top_level(async));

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

    public override async Task Where_equals_method_int(bool async)
    {
        await base.Where_equals_method_int(async);

        AssertMql(
            """
            Employees.{ "$match" : { "_id" : { "$eq" : 1 } } }
            """);
    }

    public override async Task Where_equals_using_object_overload_on_mismatched_types(bool async)
    {
        await base.Where_equals_using_object_overload_on_mismatched_types(async);

        AssertMql(
            """
            Employees.{ "$match" : { "_id" : { "$type" : -1 } } }
            """);
    }

    public override async Task Where_equals_using_int_overload_on_mismatched_types(bool async)
    {
        await base.Where_equals_using_int_overload_on_mismatched_types(async);

        AssertMql(
            """
            Employees.{ "$match" : { "_id" : { "$eq" : 1 } } }
            """);
    }

    public override async Task Where_equals_on_mismatched_types_nullable_int_long(bool async)
    {
        await base.Where_equals_on_mismatched_types_nullable_int_long(async);

        AssertMql(
            """
            Employees.{ "$match" : { "_id" : { "$type" : -1 } } }
            """,
            //
            """
            Employees.{ "$match" : { "_id" : { "$type" : -1 } } }
            """);
    }

    public override async Task Where_equals_on_mismatched_types_nullable_long_nullable_int(bool async)
    {
        await base.Where_equals_on_mismatched_types_nullable_long_nullable_int(async);

        AssertMql(
            """
            Employees.{ "$match" : { "_id" : { "$type" : -1 } } }
            """,
            //
            """
            Employees.{ "$match" : { "_id" : { "$type" : -1 } } }
            """);
    }

    public override async Task Where_equals_on_mismatched_types_int_nullable_int(bool async)
    {
        await base.Where_equals_on_mismatched_types_int_nullable_int(async);

        AssertMql(
            """
            Employees.{ "$match" : { "ReportsTo" : { "$eq" : 2 } } }
            """,
            //
            """
            Employees.{ "$match" : { "ReportsTo" : { "$eq" : 2 } } }
            """);
    }

    public override async Task Where_equals_on_matched_nullable_int_types(bool async)
    {
        await base.Where_equals_on_matched_nullable_int_types(async);

        AssertMql(
            """
            Employees.{ "$match" : { "ReportsTo" : { "$eq" : 2 } } }
            """,
            //
            """
            Employees.{ "$match" : { "ReportsTo" : { "$eq" : 2 } } }
            """);
    }

    public override async Task Where_equals_on_null_nullable_int_types(bool async)
    {
        await base.Where_equals_on_null_nullable_int_types(async);

        AssertMql(
            """
            Employees.{ "$match" : { "ReportsTo" : { "$eq" : null } } }
            """,
            //
            """
            Employees.{ "$match" : { "ReportsTo" : { "$eq" : null } } }
            """);
    }

    public override async Task Where_comparison_nullable_type_not_null(bool async)
    {
        await base.Where_comparison_nullable_type_not_null(async);

        AssertMql(
            """
            Employees.{ "$match" : { "ReportsTo" : { "$eq" : 2 } } }
            """);
    }

    public override async Task Where_comparison_nullable_type_null(bool async)
    {
        await base.Where_comparison_nullable_type_null(async);

        AssertMql(
            """
            Employees.{ "$match" : { "ReportsTo" : { "$eq" : null } } }
            """);
    }

    public override async Task Where_simple_reversed(bool async)
    {
        await base.Where_simple_reversed(async);

        AssertMql(
            """
            Customers.{ "$match" : { "City" : { "$eq" : "London" } } }
            """);
    }

    public override async Task Where_is_null(bool async)
    {
        await base.Where_is_null(async);

        AssertMql(
            """
            Customers.{ "$match" : { "Region" : { "$eq" : null } } }
            """);
    }

    public override async Task Where_null_is_null(bool async)
    {
        await base.Where_null_is_null(async);

        AssertMql(
            """
            Customers.{ "$match" : { } }
            """);
    }

    public override async Task Where_constant_is_null(bool async)
    {
        await base.Where_constant_is_null(async);

        AssertMql(
            """
            Customers.{ "$match" : { "_id" : { "$type" : -1 } } }
            """);
    }

    public override async Task Where_is_not_null(bool async)
    {
        await base.Where_is_not_null(async);

        AssertMql(
            """
            Customers.{ "$match" : { "City" : { "$ne" : null } } }
            """);
    }

    public override async Task Where_null_is_not_null(bool async)
    {
        await base.Where_null_is_not_null(async);

        AssertMql(
            """
            Customers.{ "$match" : { "_id" : { "$type" : -1 } } }
            """);
    }

    public override async Task Where_constant_is_not_null(bool async)
    {
        await base.Where_constant_is_not_null(async);

        AssertMql(
            """
            Customers.{ "$match" : { } }
            """);
    }

    public override async Task Where_identity_comparison(bool async)
    {
        await base.Where_identity_comparison(async);

        AssertMql(
            """
            Customers.{ "$match" : { "$expr" : { "$eq" : ["$City", "$City"] } } }
            """);
    }

    public override async Task Where_in_optimization_multiple(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.Where_in_optimization_multiple(async));

        AssertMql();
    }

    public override async Task Where_not_in_optimization1(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.Where_not_in_optimization1(async));

        AssertMql();
    }

    public override async Task Where_not_in_optimization2(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.Where_not_in_optimization2(async));

        AssertMql();
    }

    public override async Task Where_not_in_optimization3(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.Where_not_in_optimization3(async));

        AssertMql();
    }

    public override async Task Where_not_in_optimization4(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.Where_not_in_optimization4(async));

        AssertMql();
    }

    public override async Task Where_select_many_and(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.Where_select_many_and(async));

        AssertMql();
    }

    public override async Task Where_primitive(bool async)
    {
        await base.Where_primitive(async);

        AssertMql(
            """
Employees.{ "$limit" : 9 }, { "$match" : { "_id" : { "$eq" : 5 } } }, { "$project" : { "_id" : "$_id" } }
""");
    }

    public override async Task Where_bool_member(bool async)
    {
        await base.Where_bool_member(async);

        AssertMql(
            """
            Products.{ "$match" : { "Discontinued" : { "$eq" : true } } }
            """);
    }

    public override async Task Where_bool_member_false(bool async)
    {
        await base.Where_bool_member_false(async);

        AssertMql(
            """
            Products.{ "$match" : { "Discontinued" : { "$ne" : true } } }
            """);
    }

    public override async Task Where_bool_client_side_negated(bool async)
    {
        // Fails: Not throwing expected translation failed exception from EF. EF-X002
        await AssertTranslationFailed(() =>
            base.Where_bool_client_side_negated(async));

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

    public override async Task Where_bool_member_negated_twice(bool async)
    {
        await base.Where_bool_member_negated_twice(async);

        AssertMql(
            """
Products.{ "$match" : { "$expr" : { "$not" : [{ "$not" : [{ "$eq" : ["$Discontinued", true] }] }] } } }
""");
    }

    public override async Task Where_bool_member_shadow(bool async)
    {
        await base.Where_bool_member_shadow(async);

        AssertMql(
            """
Products.{ "$match" : { "Discontinued" : { "$eq" : true } } }
""");
    }

    public override async Task Where_bool_member_false_shadow(bool async)
    {
        await base.Where_bool_member_false_shadow(async);
        AssertMql(
            """
Products.{ "$match" : { "Discontinued" : { "$ne" : true } } }
""");
    }

    public override async Task Where_bool_member_equals_constant(bool async)
    {
        await base.Where_bool_member_equals_constant(async);

        AssertMql(
            """
            Products.{ "$match" : { "Discontinued" : { "$eq" : true } } }
            """);
    }

    public override async Task Where_bool_member_in_complex_predicate(bool async)
    {
        await base.Where_bool_member_in_complex_predicate(async);

        AssertMql(
            """
            Products.{ "$match" : { "$or" : [{ "_id" : { "$gt" : 100 }, "Discontinued" : { "$eq" : true } }, { "Discontinued" : { "$eq" : true } }] } }
            """);
    }

    public override async Task Where_bool_member_compared_to_binary_expression(bool async)
    {
        await base.Where_bool_member_compared_to_binary_expression(async);

        AssertMql(
            """
            Products.{ "$match" : { "$expr" : { "$eq" : ["$Discontinued", { "$gt" : ["$_id", 50] }] } } }
            """);
    }

    public override async Task Where_not_bool_member_compared_to_not_bool_member(bool async)
    {
        await base.Where_not_bool_member_compared_to_not_bool_member(async);

        AssertMql(
            """
Products.{ "$match" : { "$expr" : { "$eq" : [{ "$not" : ["$Discontinued"] }, { "$not" : ["$Discontinued"] }] } } }
""");
    }

    public override async Task Where_negated_boolean_expression_compared_to_another_negated_boolean_expression(bool async)
    {
        await base.Where_negated_boolean_expression_compared_to_another_negated_boolean_expression(async);

        AssertMql(
            """
Products.{ "$match" : { "$expr" : { "$eq" : [{ "$not" : [{ "$gt" : ["$_id", 50] }] }, { "$not" : [{ "$gt" : ["$_id", 20] }] }] } } }
""");
    }

    public override async Task Where_not_bool_member_compared_to_binary_expression(bool async)
    {
        await base.Where_not_bool_member_compared_to_binary_expression(async);

        AssertMql(
            """
            Products.{ "$match" : { "$expr" : { "$eq" : [{ "$not" : ["$Discontinued"] }, { "$gt" : ["$_id", 50] }] } } }
            """);
    }

    public override async Task Where_bool_parameter(bool async)
    {
        await base.Where_bool_parameter(async);

        AssertMql(
            """
            Products.{ "$match" : { "$expr" : true } }
            """);
    }

    public override async Task Where_bool_parameter_compared_to_binary_expression(bool async)
    {
        await base.Where_bool_parameter_compared_to_binary_expression(async);

        AssertMql(
            """
            Products.{ "$match" : { "$expr" : { "$ne" : [{ "$gt" : ["$_id", 50] }, { "$literal" : true }] } } }
            """);
    }

    public override async Task Where_bool_member_and_parameter_compared_to_binary_expression_nested(bool async)
    {
        await base.Where_bool_member_and_parameter_compared_to_binary_expression_nested(async);

        AssertMql(
            """
            Products.{ "$match" : { "$expr" : { "$eq" : ["$Discontinued", { "$ne" : [{ "$gt" : ["$_id", 50] }, { "$literal" : true }] }] } } }
            """);
    }

    public override async Task Where_de_morgan_or_optimized(bool async)
    {
        await base.Where_de_morgan_or_optimized(async);

        AssertMql(
            """
Products.{ "$match" : { "Discontinued" : { "$ne" : true }, "_id" : { "$not" : { "$lt" : 20 } } } }
""");
    }

    public override async Task Where_de_morgan_and_optimized(bool async)
    {
        await base.Where_de_morgan_and_optimized(async);

        AssertMql(
            """
Products.{ "$match" : { "$or" : [{ "Discontinued" : { "$ne" : true } }, { "_id" : { "$not" : { "$lt" : 20 } } }] } }
""");
    }

    public override async Task Where_complex_negated_expression_optimized(bool async)
    {
        await base.Where_complex_negated_expression_optimized(async);

        AssertMql(
            """
Products.{ "$match" : { "$and" : [{ "Discontinued" : { "$ne" : true }, "_id" : { "$lt" : 60 } }, { "_id" : { "$gt" : 30 } }] } }
""");
    }

    public override async Task Where_short_member_comparison(bool async)
    {
        await base.Where_short_member_comparison(async);

        AssertMql(
            """
            Products.{ "$match" : { "UnitsInStock" : { "$gt" : 10 } } }
            """);
    }

    public override async Task Where_comparison_to_nullable_bool(bool async)
    {
        await base.Where_comparison_to_nullable_bool(async);
        AssertMql(
            """
Customers.{ "$match" : { "_id" : { "$regularExpression" : { "pattern" : "KI\\z", "options" : "s" } } } }
""");
    }

    public override async Task Where_true(bool async)
    {
        await base.Where_true(async);
        AssertMql(
            """
Customers.{ "$match" : { } }
""");
    }

    public override async Task Where_false(bool async)
    {
        await base.Where_false(async);

        AssertMql(
            """
            Customers.{ "$match" : { "_id" : { "$type" : -1 } } }
            """);
    }

    public override async Task Where_bool_closure(bool async)
    {
        await base.Where_bool_closure(async);

#if EF8
        AssertMql(
            """
Customers.{ "$match" : { "_id" : { "$type" : -1 } } }
""",
            //
            """
Customers.{ "$match" : { "_id" : { "$eq" : "ALFKI" } } }
""");
#else
        AssertMql(
            """
Customers.{ "$match" : { "_id" : { "$type" : -1 } } }
""",
            //
            """
Customers.{ "$match" : { "_id" : { "$eq" : "ALFKI" } } }
""",
            //
            """
Customers.{ "$match" : { "_id" : { "$eq" : "ALFKI" } } }
""",
            //
            """
Customers.{ "$match" : { } }
""");
#endif
    }

    public override async Task Where_default(bool async)
    {
        await base.Where_default(async);

        AssertMql(
            """
            Customers.{ "$match" : { "Fax" : { "$eq" : null } } }
            """);
    }

    public override async Task Where_expression_invoke_1(bool async)
    {
        await base.Where_expression_invoke_1(async);

        AssertMql(
            """
            Customers.{ "$match" : { "_id" : { "$eq" : "ALFKI" } } }
            """);
    }

    public override async Task Where_expression_invoke_2(bool async)
    {
        await base.Where_expression_invoke_2(async);
        AssertMql(
            """
Orders.{ "$lookup" : { "from" : "Customers", "localField" : "CustomerID", "foreignField" : "_id", "as" : "_lookup_Customer" } }, { "$set" : { "_lookup_Customer" : { "$arrayElemAt" : ["$_lookup_Customer", 0] } } }, { "$match" : { "_lookup_Customer._id" : { "$eq" : "ALFKI" } } }
""");
    }

    public override async Task Where_expression_invoke_3(bool async)
    {
        await base.Where_expression_invoke_3(async);

        AssertMql(
            """
            Customers.{ "$match" : { "_id" : { "$eq" : "ALFKI" } } }
            """);
    }

    public override async Task Where_ternary_boolean_condition_true(bool async)
    {
        await base.Where_ternary_boolean_condition_true(async);

        AssertMql(
            """
            Products.{ "$match" : { "UnitsInStock" : { "$gte" : 20 } } }
            """);
    }

    public override async Task Where_ternary_boolean_condition_false(bool async)
    {
        await base.Where_ternary_boolean_condition_false(async);

        AssertMql(
            """
            Products.{ "$match" : { "UnitsInStock" : { "$lt" : 20 } } }
            """);
    }

    public override async Task Where_ternary_boolean_condition_with_another_condition(bool async)
    {
        await base.Where_ternary_boolean_condition_with_another_condition(async);

        AssertMql(
            """
            Products.{ "$match" : { "_id" : { "$lt" : 15 }, "UnitsInStock" : { "$gte" : 20 } } }
            """);
    }

    public override async Task Where_ternary_boolean_condition_with_false_as_result_true(bool async)
    {
        await base.Where_ternary_boolean_condition_with_false_as_result_true(async);

        AssertMql(
            """
            Products.{ "$match" : { "UnitsInStock" : { "$gte" : 20 } } }
            """);
    }

    public override async Task Where_ternary_boolean_condition_with_false_as_result_false(bool async)
    {
        await base.Where_ternary_boolean_condition_with_false_as_result_false(async);

        AssertMql(
            """
            Products.{ "$match" : { "_id" : { "$type" : -1 } } }
            """);
    }

#if EF9
    public override async Task Where_ternary_boolean_condition_negated(bool async)
    {
        await base.Where_ternary_boolean_condition_negated(async);

        AssertMql(
            """
Products.{ "$match" : { "$expr" : { "$not" : [{ "$cond" : { "if" : { "$gte" : ["$UnitsInStock", 20] }, "then" : { "$literal" : false }, "else" : { "$literal" : true } } }] } } }
""");
    }
#endif

    public override async Task Where_compare_constructed_equal(bool async)
    {
        await base.Where_compare_constructed_equal(async);

        AssertMql(
            """
            Customers.{ "$match" : { "$expr" : { "$eq" : [{ "x" : "$City" }, { "x" : { "$literal" : "London" } }] } } }
            """);
    }

    public override async Task Where_compare_constructed_multi_value_equal(bool async)
    {
        await base.Where_compare_constructed_multi_value_equal(async);

        AssertMql(
            """
            Customers.{ "$match" : { "$expr" : { "$eq" : [{ "x" : "$City", "y" : "$Country" }, { "x" : { "$literal" : "London" }, "y" : { "$literal" : "UK" } }] } } }
            """);
    }

    public override async Task Where_compare_constructed_multi_value_not_equal(bool async)
    {
        // Fails: EF upstream issue--see https://github.com/dotnet/efcore/issues/36412 (driver-LINQ mode,
        // which executes and returns wrong data). Native-only mode rejects the shape outright.
        await MongoSpecTestHelpers.AssertNativeTranslationFailedAsync(
            () => base.Where_compare_constructed_multi_value_not_equal(async), typeof(EqualException));

        if (MongoSpecTestHelpers.IsNativeOnly)
        {
            AssertMql();
        }
        else
        {
            AssertMql(
                """
                Customers.{ "$match" : { "$expr" : { "$ne" : [{ "x" : "$City", "y" : "$Country" }, { "x" : "London", "y" : "UK" }] } } }
                """);
        }
    }

    public override async Task Where_compare_tuple_constructed_equal(bool async)
    {
        await base.Where_compare_tuple_constructed_equal(async);

        AssertMql(
            """
            Customers.{ "$match" : { "$expr" : { "$eq" : [["$City"], [{ "$literal" : "London" }]] } } }
            """);
    }

    public override async Task Where_compare_tuple_constructed_multi_value_equal(bool async)
    {
        await base.Where_compare_tuple_constructed_multi_value_equal(async);

        AssertMql(
            """
            Customers.{ "$match" : { "$expr" : { "$eq" : [["$City", "$Country"], [{ "$literal" : "London" }, { "$literal" : "UK" }]] } } }
            """);
    }

    public override async Task Where_compare_tuple_constructed_multi_value_not_equal(bool async)
    {
        await base.Where_compare_tuple_constructed_multi_value_not_equal(async);

        AssertMql(
            """
            Customers.{ "$match" : { "$expr" : { "$ne" : [["$City", "$Country"], [{ "$literal" : "London" }, { "$literal" : "UK" }]] } } }
            """);
    }

    public override async Task Where_compare_tuple_create_constructed_equal(bool async)
    {
        await base.Where_compare_tuple_create_constructed_equal(async);

        AssertMql(
            """
            Customers.{ "$match" : { "$expr" : { "$eq" : [["$City"], [{ "$literal" : "London" }]] } } }
            """);
    }

    public override async Task Where_compare_tuple_create_constructed_multi_value_equal(bool async)
    {
        await base.Where_compare_tuple_create_constructed_multi_value_equal(async);

        AssertMql(
            """
            Customers.{ "$match" : { "$expr" : { "$eq" : [["$City", "$Country"], [{ "$literal" : "London" }, { "$literal" : "UK" }]] } } }
            """);
    }

    public override async Task Where_compare_tuple_create_constructed_multi_value_not_equal(bool async)
    {
        await base.Where_compare_tuple_create_constructed_multi_value_not_equal(async);

        AssertMql(
            """
            Customers.{ "$match" : { "$expr" : { "$ne" : [["$City", "$Country"], [{ "$literal" : "London" }, { "$literal" : "UK" }]] } } }
            """);
    }

    public override async Task Where_compare_null(bool async)
    {
        await base.Where_compare_null(async);

        AssertMql(
            """
            Customers.{ "$match" : { "Region" : { "$eq" : null }, "Country" : { "$eq" : "UK" } } }
            """);
    }

    public override async Task Where_Is_on_same_type(bool async)
    {
        await base.Where_Is_on_same_type(async);

        AssertMql(
            """
            Customers.{ "$match" : { } }
            """);
    }

    public override async Task Where_chain(bool async)
    {
        await base.Where_chain(async);

        AssertMql(
            """
            Orders.{ "$match" : { "CustomerID" : { "$eq" : "QUICK" }, "OrderDate" : { "$gt" : { "$date" : "1998-01-01T00:00:00Z" } } } }
            """);
    }

    public override async Task Where_navigation_contains(bool async)
    {
        await base.Where_navigation_contains(async);
        AssertMql(
            """
Customers.{ "$match" : { "_id" : { "$eq" : "ALFKI" } } }, { "$limit" : 2 }, { "$lookup" : { "from" : "Orders", "localField" : "_id", "foreignField" : "CustomerID", "as" : "_lookup_Orders" } }
""",
            //
            """
OrderDetails.{ "$match" : { "_id.OrderID" : { "$in" : [10643, 10692, 10702, 10835, 10952, 11011] } } }, { "$lookup" : { "from" : "Orders", "localField" : "_id.OrderID", "foreignField" : "_id", "as" : "_lookup_Order" } }
""");
    }

    public override async Task Where_array_index(bool async)
    {
        await base.Where_array_index(async);

        AssertMql(
            """
            Customers.{ "$match" : { "_id" : { "$eq" : "ALFKI" } } }
            """);
    }

    public override async Task Where_multiple_contains_in_subquery_with_or(bool async)
    {
        await AssertNoMultiCollectionQuerySupport(() => base.Where_multiple_contains_in_subquery_with_or(async));
        AssertMql(
        );
    }

    public override async Task Where_multiple_contains_in_subquery_with_and(bool async)
    {
        await AssertNoMultiCollectionQuerySupport(() => base.Where_multiple_contains_in_subquery_with_and(async));
        AssertMql(
        );
    }

    public override async Task Where_contains_on_navigation(bool async)
    {
        await AssertNoMultiCollectionQuerySupport(() => base.Where_contains_on_navigation(async));
        AssertMql(
        );
    }

    public override async Task Where_subquery_FirstOrDefault_is_null(bool async)
    {
        await AssertNoMultiCollectionQuerySupport(() => base.Where_subquery_FirstOrDefault_is_null(async));
        AssertMql(
        );
    }

    public override async Task Where_subquery_FirstOrDefault_compared_to_entity(bool async)
    {
        await AssertNoMultiCollectionQuerySupport(() => base.Where_subquery_FirstOrDefault_compared_to_entity(async));
        AssertMql(
        );
    }

    public override async Task TypeBinary_short_circuit(bool async)
    {
        await base.TypeBinary_short_circuit(async);

        AssertMql(
            """
            Orders.{ "$match" : { "$expr" : false } }
            """);
    }

    public override async Task Decimal_cast_to_double_works(bool async)
    {
        await base.Decimal_cast_to_double_works(async);

        AssertMql(
            """
Products.{ "$match" : { "$and" : [{ "UnitPrice" : { "$type" : "number" } }, { "$expr" : { "$gt" : [{ "$toDouble" : "$UnitPrice" }, 100.0] } }] } }
""");
    }

    public override async Task Where_is_conditional(bool async)
    {
        await base.Where_is_conditional(async);

        AssertMql(
            """
Products.{ "$match" : { "$expr" : { "$cond" : { "if" : true, "then" : { "$literal" : false }, "else" : { "$literal" : true } } } } }
""");
    }

    public override async Task Filter_non_nullable_value_after_FirstOrDefault_on_empty_collection(bool async)
    {
        await AssertNoMultiCollectionQuerySupport(() =>
            base.Filter_non_nullable_value_after_FirstOrDefault_on_empty_collection(async));
    }

    public override async Task Using_same_parameter_twice_in_query_generates_one_sql_parameter(bool async)
    {
        await base.Using_same_parameter_twice_in_query_generates_one_sql_parameter(async);

        AssertMql(
            """
Customers.{ "$match" : { "$expr" : { "$eq" : [{ "$concat" : [{ "$ifNull" : [{ "$toString" : { "$literal" : 10 } }, ""] }, { "$ifNull" : ["$_id", ""] }, { "$ifNull" : [{ "$toString" : { "$literal" : 10 } }, ""] }] }, { "$literal" : "10ALFKI10" }] } } }, { "$project" : { "_id" : "$_id" } }
""");
    }

    public override async Task Where_Queryable_ToList_Count(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.Where_Queryable_ToList_Count(async));

        AssertMql();
    }

    public override async Task Where_Queryable_ToList_Contains(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.Where_Queryable_ToList_Contains(async));

        AssertMql();
    }

    public override async Task Where_Queryable_ToArray_Count(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.Where_Queryable_ToArray_Count(async));

        AssertMql();
    }

    public override async Task Where_Queryable_ToArray_Contains(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.Where_Queryable_ToArray_Contains(async));

        AssertMql();
    }

    public override async Task Where_Queryable_AsEnumerable_Count(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.Where_Queryable_AsEnumerable_Count(async));

        AssertMql();
    }

    public override async Task Where_Queryable_AsEnumerable_Contains(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.Where_Queryable_AsEnumerable_Contains(async));

        AssertMql();
    }

    public override async Task Where_Queryable_ToList_Count_member(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.Where_Queryable_ToList_Count_member(async));

        AssertMql();
    }

    public override async Task Where_Queryable_ToArray_Length_member(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.Where_Queryable_ToArray_Length_member(async));

        AssertMql();
    }

    public override async Task Where_collection_navigation_ToList_Count(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.Where_collection_navigation_ToList_Count(async));

        AssertMql();
    }

    public override async Task Where_collection_navigation_ToList_Contains(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.Where_collection_navigation_ToList_Contains(async));

        AssertMql();
    }

    public override async Task Where_collection_navigation_ToArray_Count(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.Where_collection_navigation_ToArray_Count(async));

        AssertMql();
    }

    public override async Task Where_collection_navigation_ToArray_Contains(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.Where_collection_navigation_ToArray_Contains(async));

        AssertMql();
    }

    public override async Task Where_collection_navigation_AsEnumerable_Count(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.Where_collection_navigation_AsEnumerable_Count(async));

        AssertMql();
    }

    public override async Task Where_collection_navigation_AsEnumerable_Contains(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.Where_collection_navigation_AsEnumerable_Contains(async));

        AssertMql();
    }

    public override async Task Where_collection_navigation_ToList_Count_member(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.Where_collection_navigation_ToList_Count_member(async));

        AssertMql();
    }

    public override async Task Where_collection_navigation_ToArray_Length_member(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.Where_collection_navigation_ToArray_Length_member(async));

        AssertMql();
    }

    public override async Task Where_Queryable_AsEnumerable_Contains_negated(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.Where_Queryable_AsEnumerable_Contains_negated(async));

        AssertMql();
    }

    public override async Task Where_list_object_contains_over_value_type(bool async)
    {
        await base.Where_list_object_contains_over_value_type(async);

        AssertMql(
            """
            Orders.{ "$match" : { "_id" : { "$in" : [10248, 10249] } } }
            """);
    }

    public override async Task Where_array_of_object_contains_over_value_type(bool async)
    {
        await base.Where_array_of_object_contains_over_value_type(async);

        AssertMql(
            """
            Orders.{ "$match" : { "_id" : { "$in" : [10248, 10249] } } }
            """);
    }

    public override async Task Filter_with_EF_Property_using_closure_for_property_name(bool async)
    {
        await base.Filter_with_EF_Property_using_closure_for_property_name(async);

        AssertMql(
            """
            Customers.{ "$match" : { "_id" : { "$eq" : "ALFKI" } } }
            """);
    }

    public override async Task Filter_with_EF_Property_using_function_for_property_name(bool async)
    {
        await base.Filter_with_EF_Property_using_function_for_property_name(async);

        AssertMql(
            """
            Customers.{ "$match" : { "_id" : { "$eq" : "ALFKI" } } }
            """);
    }

    public override async Task FirstOrDefault_over_scalar_projection_compared_to_null(bool async)
    {
        await AssertNoMultiCollectionQuerySupport(() => base.FirstOrDefault_over_scalar_projection_compared_to_null(async));
    }

    public override async Task FirstOrDefault_over_scalar_projection_compared_to_not_null(bool async)
    {
        await AssertNoMultiCollectionQuerySupport(() => base.FirstOrDefault_over_scalar_projection_compared_to_not_null(async));
    }

    public override async Task FirstOrDefault_over_custom_projection_compared_to_null(bool async)
    {
        await AssertNoMultiCollectionQuerySupport(() => base.FirstOrDefault_over_custom_projection_compared_to_null(async));
    }

    public override async Task FirstOrDefault_over_custom_projection_compared_to_not_null(bool async)
    {
        await AssertNoMultiCollectionQuerySupport(() => base.FirstOrDefault_over_custom_projection_compared_to_not_null(async));
    }

    public override async Task SingleOrDefault_over_custom_projection_compared_to_null(bool async)
    {
        await AssertNoMultiCollectionQuerySupport(() => base.SingleOrDefault_over_custom_projection_compared_to_null(async));
    }

    public override async Task SingleOrDefault_over_custom_projection_compared_to_not_null(bool async)
    {
        await AssertNoMultiCollectionQuerySupport(() => base.SingleOrDefault_over_custom_projection_compared_to_not_null(async));
    }

    public override async Task LastOrDefault_over_custom_projection_compared_to_null(bool async)
    {
        await AssertNoMultiCollectionQuerySupport(() => base.LastOrDefault_over_custom_projection_compared_to_null(async));
    }

    public override async Task LastOrDefault_over_custom_projection_compared_to_not_null(bool async)
    {
        await AssertNoMultiCollectionQuerySupport(() => base.LastOrDefault_over_custom_projection_compared_to_not_null(async));
    }

    public override async Task First_over_custom_projection_compared_to_null(bool async)
    {
        await AssertNoMultiCollectionQuerySupport(() => base.First_over_custom_projection_compared_to_null(async));
    }

    public override async Task First_over_custom_projection_compared_to_not_null(bool async)
    {
        await AssertNoMultiCollectionQuerySupport(() => base.First_over_custom_projection_compared_to_not_null(async));
    }

    public override async Task ElementAt_over_custom_projection_compared_to_not_null(bool async)
    {
        await AssertNoMultiCollectionQuerySupport(() => base.ElementAt_over_custom_projection_compared_to_not_null(async));
    }

    public override async Task ElementAtOrDefault_over_custom_projection_compared_to_null(bool async)
    {
        await AssertNoMultiCollectionQuerySupport(() => base.ElementAtOrDefault_over_custom_projection_compared_to_null(async));
    }

    public override async Task Single_over_custom_projection_compared_to_null(bool async)
    {
        await AssertNoMultiCollectionQuerySupport(() => base.Single_over_custom_projection_compared_to_null(async));
    }

    public override async Task Single_over_custom_projection_compared_to_not_null(bool async)
    {
        await AssertNoMultiCollectionQuerySupport(() => base.Single_over_custom_projection_compared_to_not_null(async));
    }

    public override async Task Last_over_custom_projection_compared_to_null(bool async)
    {
        await AssertNoMultiCollectionQuerySupport(() => base.Last_over_custom_projection_compared_to_null(async));
    }

    public override async Task Last_over_custom_projection_compared_to_not_null(bool async)
    {
        await AssertNoMultiCollectionQuerySupport(() => base.Last_over_custom_projection_compared_to_not_null(async));
    }

    public override async Task Where_Contains_and_comparison(bool async)
    {
        await base.Where_Contains_and_comparison(async);

        AssertMql(
            """
            Customers.{ "$match" : { "_id" : { "$in" : ["ALFKI", "FISSA", "WHITC"] }, "City" : { "$eq" : "Seattle" } } }
            """);
    }

    public override async Task Where_Contains_or_comparison(bool async)
    {
        await base.Where_Contains_or_comparison(async);

        AssertMql(
            """
            Customers.{ "$match" : { "$or" : [{ "_id" : { "$in" : ["ALFKI", "FISSA"] } }, { "City" : { "$eq" : "Seattle" } }] } }
            """);
    }

    public override async Task GetType_on_non_hierarchy1(bool async)
    {
        await base.GetType_on_non_hierarchy1(async);

        AssertMql(
            """
            Customers.{ "$match" : { } }
            """);
    }

    public override async Task GetType_on_non_hierarchy2(bool async)
    {
        await base.GetType_on_non_hierarchy2(async);

        AssertMql(
            """
            Customers.{ "$match" : { "_id" : { "$type" : -1 } } }
            """);
    }

    public override async Task GetType_on_non_hierarchy3(bool async)
    {
        await base.GetType_on_non_hierarchy3(async);

        AssertMql(
            """
            Customers.{ "$match" : { "_id" : { "$type" : -1 } } }
            """);
    }

    public override async Task GetType_on_non_hierarchy4(bool async)
    {
        await base.GetType_on_non_hierarchy4(async);

        AssertMql(
            """
            Customers.{ "$match" : { } }
            """);
    }

    public override async Task Case_block_simplification_works_correctly(bool async)
    {
        await base.Case_block_simplification_works_correctly(async);
        AssertMql(
            """
Customers.{ "$match" : { "$expr" : { "$eq" : [{ "$cond" : { "if" : { "$eq" : [{ "$ifNull" : ["$Region", null] }, null] }, "then" : { "$literal" : "OR" }, "else" : "$Region" } }, { "$literal" : "OR" }] } } }
""");
    }

    public override async Task Where_compare_null_with_cast_to_object(bool async)
    {
        await base.Where_compare_null_with_cast_to_object(async);

        AssertMql(
            """
            Customers.{ "$match" : { "Region" : { "$eq" : null } } }
            """);
    }

    public override async Task Where_compare_with_both_cast_to_object(bool async)
    {
        await base.Where_compare_with_both_cast_to_object(async);

        AssertMql(
            """
            Customers.{ "$match" : { "City" : { "$eq" : "London" } } }
            """);
    }

    public override async Task Where_projection(bool async)
    {
        await base.Where_projection(async);

        AssertMql(
            """
Customers.{ "$match" : { "City" : { "$eq" : "London" } } }, { "$project" : { "CompanyName" : "$CompanyName", "_id" : 0 } }
""");
    }

    public override async Task Enclosing_class_settable_member_generates_parameter(bool async)
    {
        await base.Enclosing_class_settable_member_generates_parameter(async);

        AssertMql(
            """
            Orders.{ "$match" : { "_id" : { "$eq" : 10274 } } }
            """,
            //
            """
            Orders.{ "$match" : { "_id" : { "$eq" : 10275 } } }
            """);
    }

    public override async Task Enclosing_class_readonly_member_generates_parameter(bool async)
    {
        await base.Enclosing_class_readonly_member_generates_parameter(async);

        AssertMql(
            """
            Orders.{ "$match" : { "_id" : { "$eq" : 10275 } } }
            """);
    }

    public override async Task Enclosing_class_const_member_does_not_generate_parameter(bool async)
    {
        await base.Enclosing_class_const_member_does_not_generate_parameter(async);

        AssertMql(
            """
            Orders.{ "$match" : { "_id" : { "$eq" : 10274 } } }
            """);
    }

    public override async Task Generic_Ilist_contains_translates_to_server(bool async)
    {
        await base.Generic_Ilist_contains_translates_to_server(async);
        AssertMql(
            """
            Customers.{ "$match" : { "City" : { "$in" : ["Seattle"] } } }
            """);
    }

    public override async Task Multiple_OrElse_on_same_column_converted_to_in_with_overlap(bool async)
    {
        await base.Multiple_OrElse_on_same_column_converted_to_in_with_overlap(async);

        AssertMql(
            """
            Customers.{ "$match" : { "$or" : [{ "_id" : { "$eq" : "ALFKI" } }, { "_id" : { "$eq" : "ANATR" } }, { "_id" : { "$eq" : "ANTON" } }, { "_id" : { "$eq" : "ANATR" } }] } }
            """);
    }

    public override async Task Multiple_OrElse_on_same_column_with_null_constant_comparison_converted_to_in(bool async)
    {
        await base.Multiple_OrElse_on_same_column_with_null_constant_comparison_converted_to_in(async);
        AssertMql(
            """
            Customers.{ "$match" : { "$or" : [{ "Region" : { "$eq" : "WA" } }, { "Region" : { "$eq" : "OR" } }, { "Region" : { "$eq" : null } }, { "Region" : { "$eq" : "BC" } }] } }
            """);
    }

    public override async Task Constant_array_Contains_OrElse_comparison_with_constant_gets_combined_to_one_in(bool async)
    {
        await base.Constant_array_Contains_OrElse_comparison_with_constant_gets_combined_to_one_in(async);
        AssertMql(
            """
            Customers.{ "$match" : { "$or" : [{ "_id" : { "$in" : ["ALFKI", "ANATR"] } }, { "_id" : { "$eq" : "ANTON" } }] } }
            """);
    }

    public override async Task
        Constant_array_Contains_OrElse_comparison_with_constant_gets_combined_to_one_in_with_overlap(bool async)
    {
        await base.Constant_array_Contains_OrElse_comparison_with_constant_gets_combined_to_one_in_with_overlap(async);

        AssertMql(
            """
            Customers.{ "$match" : { "$or" : [{ "_id" : { "$eq" : "ANTON" } }, { "_id" : { "$in" : ["ALFKI", "ANATR"] } }, { "_id" : { "$eq" : "ALFKI" } }] } }
            """);
    }

    public override async Task Constant_array_Contains_OrElse_another_Contains_gets_combined_to_one_in_with_overlap(bool async)
    {
        await base.Constant_array_Contains_OrElse_another_Contains_gets_combined_to_one_in_with_overlap(async);

        AssertMql(
            """
            Customers.{ "$match" : { "$or" : [{ "_id" : { "$in" : ["ALFKI", "ANATR"] } }, { "_id" : { "$in" : ["ALFKI", "ANTON"] } }] } }
            """);
    }

    public override async Task Constant_array_Contains_AndAlso_another_Contains_gets_combined_to_one_in_with_overlap(bool async)
    {
        await base.Constant_array_Contains_AndAlso_another_Contains_gets_combined_to_one_in_with_overlap(async);

        AssertMql(
            """
            Customers.{ "$match" : { "$and" : [{ "_id" : { "$nin" : ["ALFKI", "ANATR"] } }, { "_id" : { "$nin" : ["ALFKI", "ANTON"] } }] } }
            """);
    }

    public override async Task Multiple_AndAlso_on_same_column_converted_to_in_using_parameters(bool async)
    {
        await base.Multiple_AndAlso_on_same_column_converted_to_in_using_parameters(async);

        AssertMql(
            """
            Customers.{ "$match" : { "$and" : [{ "_id" : { "$ne" : "ALFKI" } }, { "_id" : { "$ne" : "ANATR" } }, { "_id" : { "$ne" : "ANTON" } }] } }
            """);
    }

    public override async Task Array_of_parameters_Contains_OrElse_comparison_with_constant_gets_combined_to_one_in(bool async)
    {
        await base.Array_of_parameters_Contains_OrElse_comparison_with_constant_gets_combined_to_one_in(async);

        AssertMql(
            """
            Customers.{ "$match" : { "$or" : [{ "_id" : { "$in" : ["ALFKI", "ANATR"] } }, { "_id" : { "$eq" : "ANTON" } }] } }
            """);
    }

    public override async Task Multiple_OrElse_on_same_column_with_null_parameter_comparison_converted_to_in(bool async)
    {
        await base.Multiple_OrElse_on_same_column_with_null_parameter_comparison_converted_to_in(async);

        AssertMql(
            """
            Customers.{ "$match" : { "$or" : [{ "Region" : { "$eq" : "WA" } }, { "Region" : { "$eq" : "OR" } }, { "Region" : { "$eq" : null } }, { "Region" : { "$eq" : "BC" } }] } }
            """);
    }

    public override async Task Parameter_array_Contains_OrElse_comparison_with_constant(bool async)
    {
        await base.Parameter_array_Contains_OrElse_comparison_with_constant(async);

        AssertMql(
            """
            Customers.{ "$match" : { "$or" : [{ "_id" : { "$in" : ["ALFKI", "ANATR"] } }, { "_id" : { "$eq" : "ANTON" } }] } }
            """);
    }

    public override async Task Parameter_array_Contains_OrElse_comparison_with_parameter_with_overlap(bool async)
    {
        await base.Parameter_array_Contains_OrElse_comparison_with_parameter_with_overlap(async);

        AssertMql(
            """
            Customers.{ "$match" : { "$or" : [{ "_id" : { "$eq" : "ANTON" } }, { "_id" : { "$in" : ["ALFKI", "ANATR"] } }, { "_id" : { "$eq" : "ALFKI" } }] } }
            """);
    }

    public override async Task Two_sets_of_comparison_combine_correctly(bool async)
    {
        await base.Two_sets_of_comparison_combine_correctly(async);

        AssertMql(
            """
            Customers.{ "$match" : { "$and" : [{ "_id" : { "$in" : ["ALFKI", "ANATR"] } }, { "$or" : [{ "_id" : { "$eq" : "ANATR" } }, { "_id" : { "$eq" : "ANTON" } }] }] } }
            """);
    }

    public override async Task Two_sets_of_comparison_combine_correctly2(bool async)
    {
        await base.Two_sets_of_comparison_combine_correctly2(async);

        AssertMql(
            """
            Customers.{ "$match" : { "$or" : [{ "$and" : [{ "Region" : { "$ne" : "WA" } }, { "Region" : { "$ne" : "OR" } }, { "Region" : { "$ne" : null } }] }, { "$and" : [{ "Region" : { "$ne" : "WA" } }, { "Region" : { "$ne" : null } }] }] } }
            """);
    }

    public override async Task Filter_with_property_compared_to_null_wrapped_in_explicit_convert_to_object(bool async)
    {
        await base.Filter_with_property_compared_to_null_wrapped_in_explicit_convert_to_object(async);

        AssertMql(
            """
            Customers.{ "$match" : { "Region" : { "$eq" : null } } }
            """);
    }

    public override async Task Where_nested_field_access_closure_via_query_cache_error_null(bool async)
    {
        await base.Where_nested_field_access_closure_via_query_cache_error_null(async);

        AssertMql();
    }

    public override async Task Where_nested_field_access_closure_via_query_cache_error_method_null(bool async)
    {
        await base.Where_nested_field_access_closure_via_query_cache_error_method_null(async);

        AssertMql();
    }

    public override async Task Where_simple_shadow_projection_mixed(bool async)
    {
        await base.Where_simple_shadow_projection_mixed(async);

        AssertMql(
            """
Employees.{ "$match" : { "Title" : { "$eq" : "Sales Representative" } } }, { "$project" : { "e" : "$$ROOT", "Title" : "$Title", "_id" : 0 } }
""");
    }

    public override async Task Where_primitive_tracked(bool async)
    {
        await base.Where_primitive_tracked(async);

        AssertMql(
            """
            Employees.{ "$limit" : 9 }, { "$match" : { "_id" : { "$eq" : 5 } } }
            """);
    }

    public override async Task Where_primitive_tracked2(bool async)
    {
        await base.Where_primitive_tracked2(async);

        AssertMql(
            """
Employees.{ "$limit" : 9 }, { "$match" : { "_id" : { "$eq" : 5 } } }, { "$project" : { "e" : "$$ROOT", "_id" : 0 } }
""");
    }

    public override async Task Where_poco_closure(bool async)
    {
        await base.Where_poco_closure(async);

        AssertMql(
            """
Customers.{ "$match" : { "_id" : { "$eq" : "ALFKI" } } }, { "$project" : { "_id" : "$_id" } }
""",
            //
            """
Customers.{ "$match" : { "_id" : { "$eq" : "ANATR" } } }, { "$project" : { "_id" : "$_id" } }
""");
    }

#if !EF8

    public override async Task EF_Constant(bool async)
    {
        await base.EF_Constant(async);
        AssertMql(
            """
            Customers.{ "$match" : { "_id" : { "$eq" : "ALFKI" } } }
            """);
    }

    public override async Task EF_Constant_with_subtree(bool async)
    {
        await base.EF_Constant_with_subtree(async);
        AssertMql(
            """
            Customers.{ "$match" : { "_id" : { "$eq" : "ALFKI" } } }
            """);
    }

    public override async Task EF_Constant_does_not_parameterized_as_part_of_bigger_subtree(bool async)
    {
        await base.EF_Constant_does_not_parameterized_as_part_of_bigger_subtree(async);

        AssertMql(
            """
Customers.{ "$match" : { "$expr" : { "$eq" : ["$_id", { "$concat" : [{ "$ifNull" : [{ "$literal" : "ALF" }, ""] }, { "$literal" : "KI" }] }] } } }
""");
    }

    public override async Task EF_Constant_with_non_evaluatable_argument_throws(bool async)
    {
        await base.EF_Constant_with_non_evaluatable_argument_throws(async);

        AssertMql();
    }

#else
    public override async Task EF_Constant(bool async)
    {
        await base.EF_Constant(async);

        AssertMql(
            """
            Customers.{ "$match" : { "_id" : { "$eq" : "ALFKI" } } }
            """);
    }

    public override async Task EF_Constant_with_subtree(bool async)
    {
        await base.EF_Constant_with_subtree(async);

        AssertMql(
            """
            Customers.{ "$match" : { "_id" : { "$eq" : "ALFKI" } } }
            """);
    }

    public override async Task EF_Constant_does_not_parameterized_as_part_of_bigger_subtree(bool async)
    {
        await base.EF_Constant_does_not_parameterized_as_part_of_bigger_subtree(async);

        AssertMql(
            """
            Customers.{ "$match" : { "$expr" : { "$eq" : ["$_id", { "$concat" : [{ "$literal" : "ALF" }, { "$literal" : "KI" }] }] } } }
            """);
    }

    public override async Task EF_Constant_with_non_evaluatable_argument_throws(bool async)
    {
        await base.EF_Constant_with_non_evaluatable_argument_throws(async);

        AssertMql();
    }
#endif

#if !EF8

    public override async Task EF_Parameter(bool async)
    {
        await base.EF_Parameter(async);

        AssertMql(
            """
            Customers.{ "$match" : { "_id" : { "$eq" : "ALFKI" } } }
            """);
    }

    public override async Task EF_Parameter_with_subtree(bool async)
    {
        await base.EF_Parameter_with_subtree(async);

        AssertMql(
            """
            Customers.{ "$match" : { "_id" : { "$eq" : "ALFKI" } } }
            """);
    }

    public override async Task EF_Parameter_does_not_parameterized_as_part_of_bigger_subtree(bool async)
    {
        await base.EF_Parameter_does_not_parameterized_as_part_of_bigger_subtree(async);
        AssertMql(
            """
Customers.{ "$match" : { "$expr" : { "$eq" : ["$_id", { "$concat" : [{ "$ifNull" : [{ "$literal" : "ALF" }, ""] }, { "$literal" : "KI" }] }] } } }
""");
    }

    public override async Task EF_Parameter_with_non_evaluatable_argument_throws(bool async)
    {
        await base.EF_Parameter_with_non_evaluatable_argument_throws(async);

        AssertMql();
    }

    public override async Task Implicit_cast_in_predicate(bool async)
    {
        await base.Implicit_cast_in_predicate(async);

        AssertMql(
            """
            Orders.{ "$match" : { "CustomerID" : { "$eq" : "1337" } } }
            """,
            //
            """
            Orders.{ "$match" : { "CustomerID" : { "$eq" : "1337" } } }
            """,
            //
            """
            Orders.{ "$match" : { "CustomerID" : { "$eq" : "1337" } } }
            """,
            //
            """
            Orders.{ "$match" : { "CustomerID" : { "$eq" : "1337" } } }
            """,
            //
            """
            Orders.{ "$match" : { "CustomerID" : { "$eq" : "1337" } } }
            """);
    }

    public override async Task Interface_casting_though_generic_method(bool async)
    {
        await base.Interface_casting_though_generic_method(async);

        AssertMql(
            """
            Orders.{ "$match" : { "_id" : { "$eq" : 10252 } } }, { "$project" : { "Id" : "$_id", "_id" : 0 } }
            """,
            //
            """
            Orders.{ "$match" : { "_id" : { "$eq" : 10252 } } }, { "$project" : { "Id" : "$_id", "_id" : 0 } }
            """,
            //
            """
            Orders.{ "$match" : { "_id" : { "$eq" : 10252 } } }, { "$project" : { "Id" : "$_id", "_id" : 0 } }
            """,
            //
            """
            Orders.{ "$match" : { "_id" : { "$eq" : 10252 } } }, { "$project" : { "Id" : "$_id", "_id" : 0 } }
            """);
    }

    public override async Task Simplifiable_coalesce_over_nullable(bool async)
    {
        await base.Simplifiable_coalesce_over_nullable(async);

        AssertMql(
            """
            Orders.{ "$match" : { "_id" : { "$eq" : 10248 } } }
            """);
    }

    public override async Task Take_and_Where_evaluation_order(bool async)
    {
        await base.Take_and_Where_evaluation_order(async);

        AssertMql(
            """
            Employees.{ "$sort" : { "_id" : 1 } }, { "$limit" : 3 }, { "$match" : { "$expr" : { "$eq" : [{ "$mod" : ["$_id", 2] }, 0] } } }
            """);
    }

    public override async Task Skip_and_Where_evaluation_order(bool async)
    {
        await base.Skip_and_Where_evaluation_order(async);

        AssertMql(
            """
            Employees.{ "$sort" : { "_id" : 1 } }, { "$skip" : 3 }, { "$match" : { "$expr" : { "$eq" : [{ "$mod" : ["$_id", 2] }, 0] } } }
            """);
    }

    public override async Task Take_and_Distinct_evaluation_order(bool async)
    {
        await base.Take_and_Distinct_evaluation_order(async);

        AssertMql(
            """
            Customers.{ "$sort" : { "ContactTitle" : 1 } }, { "$limit" : 3 }, { "$group" : { "_id" : { "ContactTitle" : { "$ifNull" : ["$ContactTitle", null] } } } }, { "$project" : { "ContactTitle" : "$_id.ContactTitle", "_id" : 0 } }
            """);
    }
#endif

#if EF8 || EF9
    public override async Task Where_bitwise_or(bool async)
    {
        await base.Where_bitwise_or(async);

        AssertMql(
            """
            Customers.{ "$match" : { "$or" : [{ "_id" : { "$eq" : "ALFKI" } }, { "_id" : { "$eq" : "ANATR" } }] } }
            """);
    }

    public override async Task Where_bitwise_and(bool async)
    {
        await base.Where_bitwise_and(async);

        AssertMql(
            """
            Customers.{ "$match" : { "$and" : [{ "_id" : { "$eq" : "ALFKI" } }, { "_id" : { "$eq" : "ANATR" } }] } }
            """);
    }

    public override async Task Where_bitwise_xor(bool async)
    {
        // Fails: MongoDB does not have an xor operator EF-X013
        await AssertTranslationFailed(() =>
            base.Where_bitwise_xor(async));

        // A refused query logs no MQL when driver-LINQ is not attempted.
        if (MongoSpecTestHelpers.IsNativeOnly)
        {
            AssertMql();
            return;
        }

        AssertMql(
            """
            Customers.
            """);
    }

#endif

#if EF8 || EF9
    public override async Task Where_equals_method_string(bool async)
    {
        await base.Where_equals_method_string(async);

        AssertMql(
            """
            Customers.{ "$match" : { "City" : { "$eq" : "London" } } }
            """);
    }

    public override async Task Where_equals_method_string_with_ignore_case(bool async)
    {
        await base.Where_equals_method_string_with_ignore_case(async);

        AssertMql(
            """
            Customers.{ "$match" : { "City" : { "$regularExpression" : { "pattern" : "^London\\z", "options" : "is" } } } }
            """);
    }

    public override async Task Where_string_length(bool async)
    {
        await base.Where_string_length(async);

#if EF8 || EF9
        // EF8/EF9: .Length in a Where translates natively to $strLenCP (MongoStringLengthExpression).
        AssertMql(
"""
Customers.{ "$match" : { "$expr" : { "$eq" : [{ "$cond" : { "if" : { "$eq" : [{ "$ifNull" : ["$City", null] }, null] }, "then" : null, "else" : { "$strLenCP" : "$City" } } }, 6] } } }
""");
#else
        AssertMql(
            """
            Customers.{ "$match" : { "City" : { "$regularExpression" : { "pattern" : "^.{6}\\z", "options" : "s" } } } }
            """);
#endif
    }

    public override async Task Where_string_indexof(bool async)
    {
        await base.Where_string_indexof(async);

        AssertMql(
            """
            Customers.{ "$match" : { "$expr" : { "$ne" : [{ "$indexOfCP" : ["$City", { "$literal" : "Sea" }] }, -1] } } }
            """);
    }

    public override async Task Where_string_replace(bool async)
    {
        await base.Where_string_replace(async);

        AssertMql(
            """
            Customers.{ "$match" : { "$expr" : { "$eq" : [{ "$replaceAll" : { "input" : "$City", "find" : { "$literal" : "Sea" }, "replacement" : { "$ifNull" : [{ "$literal" : "Rea" }, ""] } } }, { "$literal" : "Reattle" }] } } }
            """);
    }

    public override async Task Where_string_substring(bool async)
    {
        await base.Where_string_substring(async);

        AssertMql(
"""
Customers.{ "$match" : { "$expr" : { "$eq" : [{ "$cond" : { "if" : { "$eq" : [{ "$ifNull" : ["$City", null] }, null] }, "then" : null, "else" : { "$substrCP" : ["$City", 1, 2] } } }, { "$literal" : "ea" }] } } }
""");
    }

    public override async Task Where_datetime_now(bool async)
    {
        await base.Where_datetime_now(async);

        AssertMql(
            """
            Customers.{ "$match" : { "$expr" : true } }
            """);
    }

    public override async Task Where_datetime_utcnow(bool async)
    {
        await base.Where_datetime_utcnow(async);

        AssertMql(
            """
            Customers.{ "$match" : { "$expr" : true } }
            """);
    }

    public override async Task Where_datetimeoffset_utcnow(bool async)
    {
        await base.Where_datetimeoffset_utcnow(async);

        AssertMql(
            """
            Customers.{ "$match" : { "$expr" : true } }
            """);
    }

    public override async Task Where_datetime_today(bool async)
    {
        await base.Where_datetime_today(async);

        AssertMql(
            """
            Employees.{ "$match" : { "$expr" : true } }
            """);
    }

    public override async Task Where_datetime_date_component(bool async)
    {
        // The EF test expects the dateTime to be UTC, but does not force this, and Mongo treats it as local.
        var myDatetime = new DateTime(1998, 5, 4, 0, 0, 0, DateTimeKind.Utc);

        await AssertQuery(
            async,
            ss => ss.Set<Order>().Where(o => o.OrderDate!.Value.Date == myDatetime));

        AssertMql(
            """
            Orders.{ "$match" : { "$expr" : { "$eq" : [{ "$dateTrunc" : { "date" : "$OrderDate", "unit" : "day" } }, { "$literal" : { "$date" : "1998-05-04T00:00:00Z" } }] } } }
            """);
    }

    public override async Task Where_date_add_year_constant_component(bool async)
    {
        await base.Where_date_add_year_constant_component(async);

        AssertMql(
            """
            Orders.{ "$match" : { "$expr" : { "$eq" : [{ "$year" : { "$dateAdd" : { "startDate" : "$OrderDate", "unit" : "year", "amount" : -1 } } }, 1997] } } }
            """);
    }

    public override async Task Where_datetime_year_component(bool async)
    {
        await base.Where_datetime_year_component(async);

        AssertMql(
            """
            Orders.{ "$match" : { "$expr" : { "$eq" : [{ "$year" : "$OrderDate" }, 1998] } } }
            """);
    }

    public override async Task Where_datetime_month_component(bool async)
    {
        await base.Where_datetime_month_component(async);

        AssertMql(
            """
            Orders.{ "$match" : { "$expr" : { "$eq" : [{ "$month" : "$OrderDate" }, 4] } } }
            """);
    }

    public override async Task Where_datetime_dayOfYear_component(bool async)
    {
        await base.Where_datetime_dayOfYear_component(async);

        AssertMql(
            """
            Orders.{ "$match" : { "$expr" : { "$eq" : [{ "$dayOfYear" : "$OrderDate" }, 68] } } }
            """);
    }

    public override async Task Where_datetime_day_component(bool async)
    {
        await base.Where_datetime_day_component(async);

        AssertMql(
            """
            Orders.{ "$match" : { "$expr" : { "$eq" : [{ "$dayOfMonth" : "$OrderDate" }, 4] } } }
            """);
    }

    public override async Task Where_datetime_hour_component(bool async)
    {
        await base.Where_datetime_hour_component(async);

        AssertMql(
            """
            Orders.{ "$match" : { "$expr" : { "$eq" : [{ "$hour" : "$OrderDate" }, 0] } } }
            """);
    }

    public override async Task Where_datetime_minute_component(bool async)
    {
        await base.Where_datetime_minute_component(async);

        AssertMql(
            """
            Orders.{ "$match" : { "$expr" : { "$eq" : [{ "$minute" : "$OrderDate" }, 0] } } }
            """);
    }

    public override async Task Where_datetime_second_component(bool async)
    {
        await base.Where_datetime_second_component(async);

        AssertMql(
            """
            Orders.{ "$match" : { "$expr" : { "$eq" : [{ "$second" : "$OrderDate" }, 0] } } }
            """);
    }

    public override async Task Where_datetime_millisecond_component(bool async)
    {
        await base.Where_datetime_millisecond_component(async);

        AssertMql(
            """
            Orders.{ "$match" : { "$expr" : { "$eq" : [{ "$millisecond" : "$OrderDate" }, 0] } } }
            """);
    }

    public override async Task Where_datetimeoffset_now_component(bool async)
    {
        // Fails: DateTimeOffset issue CSHARP-5296
        await AssertTranslationFailed(() =>
            base.Where_datetimeoffset_now_component(async));

        AssertMqlLoggedByFallback(
            """
            Orders.
            """);
    }

    public override async Task Where_datetimeoffset_utcnow_component(bool async)
    {
        // Fails: DateTimeOffset issue CSHARP-5296
        await AssertTranslationFailed(() =>
            base.Where_datetimeoffset_utcnow_component(async));

        AssertMqlLoggedByFallback(
            """
            Orders.
            """);
    }

    public override async Task Where_concat_string_int_comparison1(bool async)
    {
        await base.Where_concat_string_int_comparison1(async);

#if EF8 || EF9
        // EF8/EF9 pass the captured ints as parameters (always $literal-wrapped); EF10 inlines them as constants.
        AssertMql(
"""
Customers.{ "$match" : { "$expr" : { "$eq" : [{ "$concat" : [{ "$ifNull" : ["$_id", ""] }, { "$ifNull" : [{ "$toString" : { "$literal" : 10 } }, ""] }] }, "$CompanyName"] } } }, { "$project" : { "_id" : "$_id" } }
""");
#else
        AssertMql(
"""
Customers.{ "$match" : { "$expr" : { "$eq" : [{ "$concat" : [{ "$ifNull" : ["$_id", ""] }, { "$ifNull" : [{ "$toString" : 10 }, ""] }] }, "$CompanyName"] } } }, { "$project" : { "_id" : "$_id" } }
""");
#endif
    }

    public override async Task Where_concat_string_int_comparison2(bool async)
    {
        await base.Where_concat_string_int_comparison2(async);

#if EF8 || EF9
        // EF8/EF9 pass the captured ints as parameters (always $literal-wrapped); EF10 inlines them as constants.
        AssertMql(
"""
Customers.{ "$match" : { "$expr" : { "$eq" : [{ "$concat" : [{ "$ifNull" : [{ "$toString" : { "$literal" : 10 } }, ""] }, { "$ifNull" : ["$_id", ""] }] }, "$CompanyName"] } } }, { "$project" : { "_id" : "$_id" } }
""");
#else
        AssertMql(
"""
Customers.{ "$match" : { "$expr" : { "$eq" : [{ "$concat" : [{ "$ifNull" : [{ "$toString" : 10 }, ""] }, { "$ifNull" : ["$_id", ""] }] }, "$CompanyName"] } } }, { "$project" : { "_id" : "$_id" } }
""");
#endif
    }

    public override async Task Where_concat_string_int_comparison3(bool async)
    {
        await base.Where_concat_string_int_comparison3(async);

#if EF8 || EF9
        // EF8/EF9 pass the captured ints as parameters (always $literal-wrapped); EF10 inlines them as constants.
        AssertMql(
"""
Customers.{ "$match" : { "$expr" : { "$eq" : [{ "$concat" : [{ "$ifNull" : [{ "$toString" : { "$literal" : 30 } }, ""] }, { "$ifNull" : ["$_id", ""] }, { "$ifNull" : [{ "$toString" : { "$literal" : 21 } }, ""] }, { "$toString" : 42 }] }, "$CompanyName"] } } }, { "$project" : { "_id" : "$_id" } }
""");
#else
        AssertMql(
"""
Customers.{ "$match" : { "$expr" : { "$eq" : [{ "$concat" : [{ "$ifNull" : [{ "$toString" : 30 }, ""] }, { "$ifNull" : ["$_id", ""] }, { "$ifNull" : [{ "$toString" : 21 }, ""] }, { "$toString" : 42 }] }, "$CompanyName"] } } }, { "$project" : { "_id" : "$_id" } }
""");
#endif
    }

    public override async Task Where_concat_string_int_comparison4(bool async)
    {
        await base.Where_concat_string_int_comparison4(async);

        AssertMql(
"""
Orders.{ "$match" : { "$expr" : { "$eq" : [{ "$concat" : [{ "$ifNull" : [{ "$toString" : "$_id" }, ""] }, { "$ifNull" : ["$CustomerID", ""] }] }, "$CustomerID"] } } }, { "$project" : { "CustomerID" : "$CustomerID", "_id" : 0 } }
""");
    }

    public override async Task Where_concat_string_string_comparison(bool async)
    {
        await base.Where_concat_string_string_comparison(async);

        AssertMql(
"""
Customers.{ "$match" : { "$expr" : { "$eq" : [{ "$concat" : [{ "$ifNull" : [{ "$literal" : "A" }, ""] }, { "$ifNull" : ["$_id", ""] }] }, { "$literal" : "AALFKI" }] } } }, { "$project" : { "_id" : "$_id" } }
""");
    }

    public override async Task Where_string_concat_method_comparison(bool async)
    {
        await base.Where_string_concat_method_comparison(async);

        AssertMql(
"""
Customers.{ "$match" : { "$expr" : { "$eq" : [{ "$concat" : [{ "$ifNull" : [{ "$literal" : "A" }, ""] }, { "$ifNull" : ["$_id", ""] }] }, { "$literal" : "AAROUT" }] } } }, { "$project" : { "_id" : "$_id" } }
""");
    }

    public override async Task Where_string_concat_method_comparison_2(bool async)
    {
        await base.Where_string_concat_method_comparison_2(async);

        AssertMql(
"""
Customers.{ "$match" : { "$expr" : { "$eq" : [{ "$concat" : [{ "$ifNull" : [{ "$literal" : "A" }, ""] }, { "$ifNull" : [{ "$literal" : "B" }, ""] }, { "$ifNull" : ["$_id", ""] }] }, { "$literal" : "ABANATR" }] } } }, { "$project" : { "_id" : "$_id" } }
""");
    }

    public override async Task Where_string_concat_method_comparison_3(bool async)
    {
        await base.Where_string_concat_method_comparison_3(async);

        AssertMql(
"""
Customers.{ "$match" : { "$expr" : { "$eq" : [{ "$concat" : [{ "$ifNull" : [{ "$literal" : "A" }, ""] }, { "$ifNull" : [{ "$literal" : "B" }, ""] }, { "$ifNull" : [{ "$literal" : "C" }, ""] }, { "$ifNull" : ["$_id", ""] }] }, { "$literal" : "ABCANTON" }] } } }, { "$project" : { "_id" : "$_id" } }
""");
    }

    public override async Task Time_of_day_datetime(bool async)
    {
        await base.Time_of_day_datetime(async);

        AssertMql(
            """
            Orders.{ "$project" : { "_v" : { "$dateDiff" : { "startDate" : { "$dateTrunc" : { "date" : "$OrderDate", "unit" : "day" } }, "endDate" : "$OrderDate", "unit" : "millisecond" } }, "_id" : 0 } }
            """);
    }

    public override async Task Like_with_non_string_column_using_ToString(bool async)
    {
        // Fails: translation of Like issue EF-222
        await AssertTranslationFailed(() =>
            base.Like_with_non_string_column_using_ToString(async));

        AssertMqlLoggedByFallback(
            """
            Orders.
            """);
    }

    public override async Task Like_with_non_string_column_using_double_cast(bool async)
    {
        // Fails: translation of Like issue EF-222
        await AssertTranslationFailed(() =>
            base.Like_with_non_string_column_using_double_cast(async));

        AssertMqlLoggedByFallback(
            """
            Orders.
            """);
    }

    public override async Task Where_Like_and_comparison(bool async)
    {
        await base.Where_Like_and_comparison(async);

        AssertMql(
            """
            Customers.{ "$match" : { "_id" : { "$regularExpression" : { "pattern" : "^F.*\\z", "options" : "is" } }, "City" : { "$eq" : "Seattle" } } }
            """);
    }

    public override async Task Where_Like_or_comparison(bool async)
    {
        await base.Where_Like_or_comparison(async);

        AssertMql(
            """
            Customers.{ "$match" : { "$or" : [{ "_id" : { "$regularExpression" : { "pattern" : "^F.*\\z", "options" : "is" } } }, { "City" : { "$eq" : "Seattle" } }] } }
            """);
    }

#endif

    // A translation refusal logs MQL only when the driver-LINQ fallback attempts the query first; NativeOnly refuses before that.
    private void AssertMqlLoggedByFallback(params string[] expected)
        => AssertMql(MongoSpecTestHelpers.IsNativeOnly ? [] : expected);

    private void AssertMql(params string[] expected)
        => Fixture.TestMqlLoggerFactory.AssertBaseline(expected);

    protected override void ClearLog()
        => Fixture.TestMqlLoggerFactory.Clear();

    // Fails: Cross-document navigation access issue EF-216
    private static Task AssertNoMultiCollectionQuerySupport(Func<Task> query)
        => MongoSpecTestHelpers.AssertNoMultiCollectionQuerySupportAsync(query);

    protected new static Task AssertTranslationFailed(Func<Task> query)
        => MongoSpecTestHelpers.AssertNativeTranslationFailedAsync(query);

#if EF11

    public override async Task Where_Queryable_conditional_not_null_check_with_Contains(bool async, bool withNull)
    {
        if (withNull)
        {
            await base.Where_Queryable_conditional_not_null_check_with_Contains(async, withNull);

            AssertMql(
                """
                Customers.{ "$match" : { "_id" : { "$type" : -1 } } }
                """);
        }
        else
        {
            // Fails: Queryable Contains with a conditional null check fails driver translation when withNull is false
            await MongoAssert.AssertTranslationFailed(() => base.Where_Queryable_conditional_not_null_check_with_Contains(async, withNull));
        }
    }

    public override async Task Where_Queryable_conditional_null_check_with_Contains(bool async, bool withNull)
    {
        if (withNull)
        {
            await base.Where_Queryable_conditional_null_check_with_Contains(async, withNull);

            AssertMql(
                """
                Customers.{ "$match" : { } }
                """);
        }
        else
        {
            // Fails: Queryable Contains with a conditional null check fails driver translation when withNull is false
            await MongoAssert.AssertTranslationFailed(() => base.Where_Queryable_conditional_null_check_with_Contains(async, withNull));
        }
    }

    public override async Task Where_Enumerable_conditional_not_null_check_with_Contains(bool async, bool withNull)
    {
        await base.Where_Enumerable_conditional_not_null_check_with_Contains(async, withNull);

        if (!withNull)
        {
            AssertMql(
                """
                Customers.{ "$match" : { "_id" : { "$in" : ["ALFKI", "ANATR"] } } }
                """);
        }
        else
        {
            AssertMql(
                """
                Customers.{ "$match" : { "_id" : { "$type" : -1 } } }
                """);
        }
    }

    public override async Task Where_Enumerable_conditional_null_check_with_Contains(bool async, bool withNull)
    {
        await base.Where_Enumerable_conditional_null_check_with_Contains(async, withNull);

        if (!withNull)
        {
            AssertMql(
                """
                Customers.{ "$match" : { "$or" : [{ "_id" : { "$type" : -1 } }, { "_id" : { "$nin" : ["ALFKI", "ANATR"] } }] } }
                """);
        }
        else
        {
            AssertMql(
                """
                Customers.{ "$match" : { } }
                """);
        }
    }

#endif
}
