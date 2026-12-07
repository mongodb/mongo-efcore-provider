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

using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.TestUtilities;
#if !EF11
using Xunit.Abstractions;
#endif

namespace MongoDB.EntityFrameworkCore.SpecificationTests.Query;

public class NorthwindJoinQueryMongoTest : NorthwindJoinQueryTestBase<NorthwindQueryMongoFixture<NoopModelCustomizer>>
{
    public NorthwindJoinQueryMongoTest(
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

    public override async Task LeftJoin(bool async)
    {
        await base.LeftJoin(async);

        AssertMql(
            """
Customers.{ "$lookup" : { "from" : "Orders", "localField" : "_id", "foreignField" : "CustomerID", "as" : "_lookup_Orders" } }, { "$unwind" : { "path" : "$_lookup_Orders", "preserveNullAndEmptyArrays" : true } }, { "$set" : { "_lookup_Orders" : { "$ifNull" : ["$_lookup_Orders", null] } } }
""");
    }

    public override async Task RightJoin(bool async)
    {
        // Fails: RightJoin not supported EF-X018
        await AssertTranslationFailed(() => base.RightJoin(async));

        AssertMql(
        );
    }

    public override async Task GroupJoin_aggregate_anonymous_key_selectors(bool async)
    {
        // Fails: GroupJoin shape not translated EF-X023
        await AssertTranslationFailed(() => base.GroupJoin_aggregate_anonymous_key_selectors(async));

        AssertMql(
        );
    }

    public override async Task GroupJoin_aggregate_anonymous_key_selectors2(bool async)
    {
        // Fails: GroupJoin shape not translated EF-X023
        await AssertTranslationFailed(() => base.GroupJoin_aggregate_anonymous_key_selectors2(async));

        AssertMql(
        );
    }

    public override async Task GroupJoin_aggregate_anonymous_key_selectors_one_argument(bool async)
    {
        // Fails: GroupJoin shape not translated EF-X023
        await AssertTranslationFailed(() => base.GroupJoin_aggregate_anonymous_key_selectors_one_argument(async));

        AssertMql(
        );
    }

    public override async Task GroupJoin_aggregate_nested_anonymous_key_selectors(bool async)
    {
        // EF Core upstream issue 35028: nested anonymous-type key selectors in GroupJoin cause translation failure
        await base.GroupJoin_aggregate_nested_anonymous_key_selectors(async);

        AssertMql(
        );
    }

    public override async Task Join_with_key_selectors_being_nested_anonymous_objects(bool async)
    {
        // Fails: Join shape not translated EF-X017
        await AssertTranslationFailed(() => base.Join_with_key_selectors_being_nested_anonymous_objects(async));

        AssertMql(
        );
    }

#endif

    public override async Task Join_customers_orders_projection(bool async)
    {
        await base.Join_customers_orders_projection(async);
        AssertMql(
            """
Customers.{ "$lookup" : { "from" : "Orders", "localField" : "_id", "foreignField" : "CustomerID", "as" : "_lookup_Orders" } }, { "$unwind" : { "path" : "$_lookup_Orders", "preserveNullAndEmptyArrays" : false } }, { "$project" : { "ContactName" : "$ContactName", "OrderID" : "$_lookup_Orders._id", "_id" : 0 } }
""");
    }

    public override async Task Join_customers_orders_entities(bool async)
    {
        await base.Join_customers_orders_entities(async);

        AssertMql(
            """
Customers.{ "$match" : { "_id" : { "$regularExpression" : { "pattern" : "^F", "options" : "s" } } } }, { "$lookup" : { "from" : "Orders", "localField" : "_id", "foreignField" : "CustomerID", "as" : "_lookup_Orders" } }, { "$unwind" : { "path" : "$_lookup_Orders", "preserveNullAndEmptyArrays" : false } }
""");
    }

    public override async Task Join_select_many(bool async)
    {
        await AssertTranslationFailed(() => base.Join_select_many(async));

        AssertMql(
        );
    }

    public override async Task Client_Join_select_many(bool async)
    {
        await base.Client_Join_select_many(async);

        AssertMql();
    }

    public override async Task Join_customers_orders_select(bool async)
    {
        await base.Join_customers_orders_select(async);
        AssertMql(
            """
Customers.{ "$lookup" : { "from" : "Orders", "localField" : "_id", "foreignField" : "CustomerID", "as" : "_lookup_Orders" } }, { "$unwind" : { "path" : "$_lookup_Orders", "preserveNullAndEmptyArrays" : false } }, { "$project" : { "ContactName" : "$ContactName", "OrderID" : "$_lookup_Orders._id", "_id" : 0 } }
""");
    }

    public override async Task Join_customers_orders_with_subquery(bool async)
    {
        // Fails: Join/GroupJoin inner sub-query (filtered/ordered) not supported EF-X022
        await AssertTranslationFailed(() =>
            base.Join_customers_orders_with_subquery(async));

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

    public override async Task Join_customers_orders_with_subquery_with_take(bool async)
    {
        // Fails: Join/GroupJoin inner sub-query (filtered/ordered) not supported EF-X022
        await AssertTranslationFailed(() =>
            base.Join_customers_orders_with_subquery_with_take(async));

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

    public override async Task Join_customers_orders_with_subquery_anonymous_property_method(bool async)
    {
        // Fails: Join/GroupJoin inner sub-query (filtered/ordered) not supported EF-X022
        await AssertTranslationFailed(() =>
            base.Join_customers_orders_with_subquery_anonymous_property_method(async));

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

    public override async Task Join_customers_orders_with_subquery_anonymous_property_method_with_take(bool async)
    {
        // Fails: Join/GroupJoin inner sub-query (filtered/ordered) not supported EF-X022
        await AssertTranslationFailed(() =>
            base.Join_customers_orders_with_subquery_anonymous_property_method_with_take(async));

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

    public override async Task Join_customers_orders_with_subquery_predicate(bool async)
    {
        // Fails: Join/GroupJoin inner sub-query (filtered/ordered) not supported EF-X022
        await AssertTranslationFailed(() =>
            base.Join_customers_orders_with_subquery_predicate(async));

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

    public override async Task Join_customers_orders_with_subquery_predicate_with_take(bool async)
    {
        // Fails: Join/GroupJoin inner sub-query (filtered/ordered) not supported EF-X022
        await AssertTranslationFailed(() =>
            base.Join_customers_orders_with_subquery_predicate_with_take(async));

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

    public override async Task Join_composite_key(bool async)
    {
        // EF-436: an anonymous-type key of simple properties is a navigation-less $lookup over every member pair.
        await base.Join_composite_key(async);

        AssertMql(
            """
Customers.{ "$match" : { "_id" : { "$regularExpression" : { "pattern" : "^F", "options" : "s" } } } }, { "$lookup" : { "from" : "Orders", "let" : { "k0" : { "$ifNull" : ["$_id", null] }, "k1" : { "$ifNull" : ["$_id", null] } }, "pipeline" : [{ "$match" : { "$expr" : { "$and" : [{ "$eq" : [{ "$ifNull" : ["$CustomerID", null] }, "$$k0"] }, { "$eq" : [{ "$ifNull" : ["$CustomerID", null] }, "$$k1"] }] } } }], "as" : "_lookup_Order" } }, { "$unwind" : { "path" : "$_lookup_Order", "preserveNullAndEmptyArrays" : false } }
""");
    }

    public override async Task Join_complex_condition(bool async)
    {
        // Fails: Join shape not translated EF-X017
        await AssertTranslationFailed(() =>
            base.Join_complex_condition(async));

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

    public override async Task Join_same_collection_multiple(bool async)
    {
        // Fails: two navigation-less same-target-type joins chained off root, both plain inner Join;
        // StripJoinForLookup declines the shape (bare key-equality hop has no navigation for the strip
        // to key on) and the entity-shaped result can't fall back to driver-native rendering the way a
        // scalar projection can (see GuardAgainstUnstrippableMultiJoin) - EF-X024
        await AssertTranslationFailed(() => base.Join_same_collection_multiple(async));

        AssertMql(
        );
    }

    public override async Task Join_same_collection_force_alias_uniquefication(bool async)
    {
        await base.Join_same_collection_force_alias_uniquefication(async);

        AssertMql(
            """
Orders.{ "$match" : { "CustomerID" : { "$regularExpression" : { "pattern" : "^F", "options" : "s" } } } }, { "$lookup" : { "from" : "Orders", "localField" : "CustomerID", "foreignField" : "CustomerID", "as" : "_lookup_Order" } }, { "$unwind" : { "path" : "$_lookup_Order", "preserveNullAndEmptyArrays" : false } }
""");
    }

    public override async Task GroupJoin_simple(bool async)
    {
        await base.GroupJoin_simple(async);

        AssertMql(
            """
Customers.{ "$match" : { "_id" : { "$regularExpression" : { "pattern" : "^F", "options" : "s" } } } }, { "$lookup" : { "from" : "Orders", "localField" : "_id", "foreignField" : "CustomerID", "as" : "_lookup_Orders" } }, { "$unwind" : { "path" : "$_lookup_Orders", "preserveNullAndEmptyArrays" : false } }
""");
    }

    public override async Task GroupJoin_simple2(bool async)
    {
        await base.GroupJoin_simple2(async);

        AssertMql(
            """
Customers.{ "$lookup" : { "from" : "Orders", "localField" : "_id", "foreignField" : "CustomerID", "as" : "_lookup_Orders" } }, { "$unwind" : { "path" : "$_lookup_Orders", "preserveNullAndEmptyArrays" : false } }
""");
    }

    public override async Task GroupJoin_simple3(bool async)
    {
        await base.GroupJoin_simple3(async);
        AssertMql(
            """
Customers.{ "$lookup" : { "from" : "Orders", "localField" : "_id", "foreignField" : "CustomerID", "as" : "_lookup_Orders" } }, { "$unwind" : { "path" : "$_lookup_Orders", "preserveNullAndEmptyArrays" : false } }, { "$project" : { "OrderID" : "$_lookup_Orders._id", "_id" : 0 } }
""");
    }

    public override async Task GroupJoin_simple_ordering(bool async)
    {
        await base.GroupJoin_simple_ordering(async);

        AssertMql(
            """
Customers.{ "$match" : { "_id" : { "$regularExpression" : { "pattern" : "^F", "options" : "s" } } } }, { "$sort" : { "City" : 1 } }, { "$lookup" : { "from" : "Orders", "localField" : "_id", "foreignField" : "CustomerID", "as" : "_lookup_Orders" } }, { "$unwind" : { "path" : "$_lookup_Orders", "preserveNullAndEmptyArrays" : false } }
""");
    }

    public override async Task GroupJoin_simple_subquery(bool async)
    {
        // Fails: Join/GroupJoin inner sub-query (filtered/ordered) not supported EF-X022
        await AssertTranslationFailed(() =>
            base.GroupJoin_simple_subquery(async));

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

    public override async Task GroupJoin_as_final_operator(bool async)
    {
        await AssertTranslationFailed(() => base.GroupJoin_as_final_operator(async));

        AssertMql(
        );
    }

    public override async Task Unflattened_GroupJoin_composed(bool async)
    {
        // Fails: an unflattened GroupJoin whose group is projected raw is not translated (GroupJoin shapes not
        // translated) EF-X023
        await AssertTranslationFailed(() => base.Unflattened_GroupJoin_composed(async));

        AssertMql(
        );
    }

    public override async Task Unflattened_GroupJoin_composed_2(bool async)
    {
        // Fails: same unflattened-GroupJoin shape as Unflattened_GroupJoin_composed above: EF Core rewrites the
        // GroupJoin into a correlated DbSet<Order>().Where(...) in the projection, which the provider's projection
        // binder can't translate (InvalidOperationException, every mode). EF-X023
        await AssertTranslationFailed(() => base.Unflattened_GroupJoin_composed_2(async));

        AssertMql(
        );
    }

    public override async Task GroupJoin_DefaultIfEmpty(bool async)
    {
        await base.GroupJoin_DefaultIfEmpty(async);

        AssertMql(
            """
Customers.{ "$match" : { "_id" : { "$regularExpression" : { "pattern" : "^F", "options" : "s" } } } }, { "$lookup" : { "from" : "Orders", "localField" : "_id", "foreignField" : "CustomerID", "as" : "_lookup_Orders" } }, { "$unwind" : { "path" : "$_lookup_Orders", "preserveNullAndEmptyArrays" : true } }, { "$set" : { "_lookup_Orders" : { "$ifNull" : ["$_lookup_Orders", null] } } }
""");
    }

    public override async Task GroupJoin_DefaultIfEmpty_multiple(bool async)
    {
        // EF-375: two joins onto the same target type flatten to one $lookup per join instead of
        // leaving the driver to nest the document twice (which threw at shaper time). On EF8/EF9 nav-expansion
        // produces EF Core's internal LeftJoin shim (Microsoft.EntityFrameworkCore.Internal.QueryableExtensions
        // .LeftJoin) rather than the BCL Queryable.LeftJoin; both are recognized, so this is native everywhere.
        await base.GroupJoin_DefaultIfEmpty_multiple(async);

        AssertMql(
            """
Customers.{ "$match" : { "_id" : { "$regularExpression" : { "pattern" : "^F", "options" : "s" } } } }, { "$lookup" : { "from" : "Orders", "localField" : "_id", "foreignField" : "CustomerID", "as" : "_lookup_Orders_1" } }, { "$unwind" : { "path" : "$_lookup_Orders_1", "preserveNullAndEmptyArrays" : true } }, { "$set" : { "_lookup_Orders_1" : { "$ifNull" : ["$_lookup_Orders_1", null] } } }, { "$lookup" : { "from" : "Orders", "localField" : "_id", "foreignField" : "CustomerID", "as" : "_lookup_Orders" } }, { "$unwind" : { "path" : "$_lookup_Orders", "preserveNullAndEmptyArrays" : true } }, { "$set" : { "_lookup_Orders" : { "$ifNull" : ["$_lookup_Orders", null] } } }
""");
    }

    public override async Task GroupJoin_DefaultIfEmpty2(bool async)
    {
#if EF10 || EF8 || EF9 || EF11
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: GroupJoin shape not translated on EF8/EF9 EF-X016; on EF10 the flattened
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.GroupJoin_DefaultIfEmpty2(async));
            return;
        }
#endif

        // The filtered inner side is carried in the $lookup sub-pipeline; the base test checks the rows.
        await base.GroupJoin_DefaultIfEmpty2(async);

        AssertMql(
            """
Employees.{ "$lookup" : { "from" : "Orders", "localField" : "_id", "foreignField" : "EmployeeID", "pipeline" : [{ "$match" : { "CustomerID" : { "$regularExpression" : { "pattern" : "^F", "options" : "s" } } } }], "as" : "_lookup_Order" } }, { "$unwind" : { "path" : "$_lookup_Order", "preserveNullAndEmptyArrays" : true } }, { "$project" : { "e" : "$$ROOT", "_lookup_Order" : "$_lookup_Order", "_id" : 0 } }
""");
    }

    public override async Task GroupJoin_DefaultIfEmpty3(bool async)
    {
        await base.GroupJoin_DefaultIfEmpty3(async);

        AssertMql(
            """
Customers.{ "$sort" : { "_id" : 1 } }, { "$limit" : 1 }, { "$lookup" : { "from" : "Orders", "localField" : "_id", "foreignField" : "CustomerID", "as" : "_lookup_Orders" } }, { "$unwind" : { "path" : "$_lookup_Orders", "preserveNullAndEmptyArrays" : true } }, { "$set" : { "_lookup_Orders" : { "$ifNull" : ["$_lookup_Orders", null] } } }
""");
    }

    public override async Task GroupJoin_Where(bool async)
    {
        await base.GroupJoin_Where(async);

        AssertMql(
            """
Customers.{ "$lookup" : { "from" : "Orders", "localField" : "_id", "foreignField" : "CustomerID", "as" : "_lookup_Orders" } }, { "$unwind" : { "path" : "$_lookup_Orders", "preserveNullAndEmptyArrays" : false } }, { "$match" : { "_lookup_Orders.CustomerID" : "ALFKI" } }
""");
    }

    public override async Task GroupJoin_Where_OrderBy(bool async)
    {
        await base.GroupJoin_Where_OrderBy(async);

        AssertMql(
            """
Customers.{ "$lookup" : { "from" : "Orders", "localField" : "_id", "foreignField" : "CustomerID", "as" : "_lookup_Orders" } }, { "$unwind" : { "path" : "$_lookup_Orders", "preserveNullAndEmptyArrays" : false } }, { "$match" : { "$or" : [{ "_lookup_Orders.CustomerID" : "ALFKI" }, { "_id" : "ANATR" }] } }, { "$sort" : { "City" : 1 } }
""");
    }

    public override async Task GroupJoin_DefaultIfEmpty_Where(bool async)
    {
        await base.GroupJoin_DefaultIfEmpty_Where(async);

        AssertMql(
            """
Customers.{ "$lookup" : { "from" : "Orders", "localField" : "_id", "foreignField" : "CustomerID", "as" : "_lookup_Orders" } }, { "$unwind" : { "path" : "$_lookup_Orders", "preserveNullAndEmptyArrays" : true } }, { "$set" : { "_lookup_Orders" : { "$ifNull" : ["$_lookup_Orders", null] } } }, { "$match" : { "_lookup_Orders" : { "$ne" : null }, "_lookup_Orders.CustomerID" : "ALFKI" } }
""");
    }

    public override async Task Join_GroupJoin_DefaultIfEmpty_Where(bool async)
    {
        // Fails: Where over a flattened multi-join chain is not translated EF-X024.
        // This shape has two INDEPENDENT joins onto the same target type (Orders), each with its own
        // forced-unwind $lookup (EF-375). The composed Where can't be reattached to one of them
        // unambiguously - both lookups resolve the same navigation with no chaining/prefix relationship
        // to disambiguate by (see EF-369's TransparentIdentifierToLookupFieldRewriter.ResolveLookup,
        // designed for self-referencing CHAINS, not independent siblings) - so the strip declines and,
        // since native rendering can't represent two forced-unwind lookups either, translation is
        // rejected rather than risk falling back to a native pipeline that would silently double-nest.
        await AssertTranslationFailed(() => base.Join_GroupJoin_DefaultIfEmpty_Where(async));
        AssertMql();
    }

    public override async Task GroupJoin_DefaultIfEmpty_Project(bool async)
    {
        await base.GroupJoin_DefaultIfEmpty_Project(async);

        AssertMql(
            """
Customers.{ "$lookup" : { "from" : "Orders", "localField" : "_id", "foreignField" : "CustomerID", "as" : "_lookup_Orders" } }, { "$unwind" : { "path" : "$_lookup_Orders", "preserveNullAndEmptyArrays" : true } }, { "$set" : { "_lookup_Orders" : { "$ifNull" : ["$_lookup_Orders", null] } } }, { "$project" : { "_v" : "$_lookup_Orders._id", "_id" : 0 } }
""");
    }

    public override async Task GroupJoin_SelectMany_subquery_with_filter(bool async)
    {
#if EF10 || EF8 || EF9 || EF11
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: Join/GroupJoin inner sub-query (filtered/ordered) not supported EF-X022
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.GroupJoin_SelectMany_subquery_with_filter(async));
            return;
        }
#endif

        // The filtered inner side is carried in the $lookup sub-pipeline; the base test checks the rows.
        await base.GroupJoin_SelectMany_subquery_with_filter(async);

        AssertMql(
            """
Customers.{ "$lookup" : { "from" : "Orders", "localField" : "_id", "foreignField" : "CustomerID", "pipeline" : [{ "$match" : { "_id" : { "$gt" : 5 } } }], "as" : "_lookup_Orders" } }, { "$unwind" : { "path" : "$_lookup_Orders", "preserveNullAndEmptyArrays" : false } }, { "$project" : { "ContactName" : "$ContactName", "OrderID" : "$_lookup_Orders._id", "_id" : 0 } }
""");
    }

    public override async Task GroupJoin_SelectMany_subquery_with_filter_orderby(bool async)
    {
        // Fails: Subquery selection EF-X001
        await AssertTranslationFailed(() => base.GroupJoin_SelectMany_subquery_with_filter_orderby(async));

        AssertMql(
        );
    }

    public override async Task GroupJoin_SelectMany_subquery_with_filter_and_DefaultIfEmpty(bool async)
    {
#if EF10 || EF8 || EF9 || EF11
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: Subquery selection EF-X001; on EF10 the join inner is a filtered sub-query EF-X022
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.GroupJoin_SelectMany_subquery_with_filter_and_DefaultIfEmpty(async));
            return;
        }
#endif

        // The filtered inner side is carried in the $lookup sub-pipeline; the base test checks the rows.
        await base.GroupJoin_SelectMany_subquery_with_filter_and_DefaultIfEmpty(async);

        AssertMql(
            """
Customers.{ "$match" : { "_id" : { "$regularExpression" : { "pattern" : "^F", "options" : "s" } } } }, { "$lookup" : { "from" : "Orders", "localField" : "_id", "foreignField" : "CustomerID", "pipeline" : [{ "$match" : { "_id" : { "$gt" : 5 } } }], "as" : "_lookup_Orders" } }, { "$unwind" : { "path" : "$_lookup_Orders", "preserveNullAndEmptyArrays" : true } }, { "$project" : { "ContactName" : "$ContactName", "_lookup_Orders" : "$_lookup_Orders", "_id" : 0 } }
""");
    }

    public override async Task GroupJoin_SelectMany_subquery_with_filter_orderby_and_DefaultIfEmpty(bool async)
    {
        await AssertTranslationFailed(() => base.GroupJoin_SelectMany_subquery_with_filter_orderby_and_DefaultIfEmpty(async));

        AssertMql(
        );
    }

    public override async Task GroupJoin_Subquery_with_Take_Then_SelectMany_Where(bool async)
    {
        // Fails: Join/GroupJoin inner sub-query (filtered/ordered) not supported EF-X022
        await AssertTranslationFailed(() =>
            base.GroupJoin_Subquery_with_Take_Then_SelectMany_Where(async));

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

    public override async Task Inner_join_with_tautology_predicate_converts_to_cross_join(bool async)
    {
        // Fails: Multiple query roots issue EF-220, and Join/GroupJoin inner sub-query (filtered/ordered) not
        // supported EF-X022. Only the inner `Orders.OrderBy(o => o.OrderID).Take(10)` matters: driver 3.11 rejects
        // a sorted+paged join inner with ExpressionNotSupportedException (see docs/failing-spec-tests.md § EF-X022).
        // The outer collection is logged first, so a partial "Customers." pipeline is captured.
        await MongoSpecTestHelpers.AssertNativeTranslationFailedAsync(
            () => base.Inner_join_with_tautology_predicate_converts_to_cross_join(async));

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

    public override async Task Left_join_with_tautology_predicate_doesnt_convert_to_cross_join(bool async)
    {
        // Fails: Multiple query roots issue EF-220, and Join/GroupJoin inner sub-query (filtered/ordered) not
        // supported EF-X022. As in Inner_join_with_tautology_predicate_converts_to_cross_join, driver 3.11 rejects
        // the sorted+paged inner after logging the outer collection, on every EF version.
        await MongoSpecTestHelpers.AssertNativeTranslationFailedAsync(
            () => base.Left_join_with_tautology_predicate_doesnt_convert_to_cross_join(async));

#if EF8 || EF9
        AssertMqlLoggedByFallback(
    """
            Customers.
            """);
#else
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
#endif
    }

    public override async Task SelectMany_with_client_eval(bool async)
    {
        // Fails: Multiple query roots issue EF-220
        await AssertTranslationFailed(() => base.SelectMany_with_client_eval(async));

        AssertMql(
        );
    }

    public override async Task SelectMany_with_client_eval_with_collection_shaper(bool async)
    {
        // Fails: Multiple query roots issue EF-220
        await AssertTranslationFailed(() => base.SelectMany_with_client_eval_with_collection_shaper(async));

        AssertMql(
        );
    }

    public override async Task SelectMany_with_client_eval_with_collection_shaper_ignored(bool async)
    {
        await AssertTranslationFailed(() => base.SelectMany_with_client_eval_with_collection_shaper_ignored(async));

        AssertMql(
        );
    }

    public override async Task SelectMany_with_client_eval_with_constructor(bool async)
    {
        // Fails: Multiple query roots issue EF-220
        await AssertTranslationFailed(() => base.SelectMany_with_client_eval_with_constructor(async));

        AssertMql(
        );
    }

    public override async Task SelectMany_with_selecting_outer_entity(bool async)
    {
        // Fails: Multiple query roots issue EF-220
        await AssertTranslationFailed(() => base.SelectMany_with_selecting_outer_entity(async));

        AssertMql(
        );
    }

    public override async Task SelectMany_with_selecting_outer_element(bool async)
    {
        // Fails: Multiple query roots issue EF-220
        await AssertTranslationFailed(() => base.SelectMany_with_selecting_outer_element(async));

        AssertMql(
        );
    }

    public override async Task SelectMany_with_selecting_outer_entity_column_and_inner_column(bool async)
    {
        // Fails: Multiple query roots issue EF-220
        await AssertTranslationFailed(() => base.SelectMany_with_selecting_outer_entity_column_and_inner_column(async));

        AssertMql(
        );
    }

    public override async Task SelectMany_correlated_subquery_take(bool async)
    {
        await AssertTranslationFailed(() => base.SelectMany_correlated_subquery_take(async));

        AssertMql(
        );
    }

    public override async Task Distinct_SelectMany_correlated_subquery_take(bool async)
    {
        await AssertTranslationFailed(() => base.Distinct_SelectMany_correlated_subquery_take(async));

        AssertMql(
        );
    }

    public override async Task Distinct_SelectMany_correlated_subquery_take_2(bool async)
    {
        // Fails: Subquery selection EF-X001
        await AssertTranslationFailed(() => base.Distinct_SelectMany_correlated_subquery_take_2(async));

        AssertMql(
        );
    }

    public override async Task Take_SelectMany_correlated_subquery_take(bool async)
    {
        await AssertTranslationFailed(() => base.Take_SelectMany_correlated_subquery_take(async));

        AssertMql(
        );
    }

    public override async Task Take_in_collection_projection_with_FirstOrDefault_on_top_level(bool async)
    {
        // Fails: Subquery selection EF-X001
        await AssertTranslationFailed(() => base.Take_in_collection_projection_with_FirstOrDefault_on_top_level(async));

        AssertMql(
        );
    }

    public override async Task Condition_on_entity_with_include(bool async)
    {
        // Failed: Throws ExpressionNotSupportedException (query not translated)
        await base.Condition_on_entity_with_include(async);
        AssertMql(
            """
Customers.{ "$match" : { "_id" : { "$regularExpression" : { "pattern" : "^F", "options" : "s" } } } }, { "$lookup" : { "from" : "Orders", "localField" : "_id", "foreignField" : "CustomerID", "as" : "_lookup_Orders" } }, { "$unwind" : { "path" : "$_lookup_Orders", "preserveNullAndEmptyArrays" : true } }, { "$set" : { "_lookup_Orders" : { "$ifNull" : ["$_lookup_Orders", null] } } }, { "$project" : { "a" : { "$cond" : { "if" : { "$ne" : ["$_lookup_Orders", null] }, "then" : "$_lookup_Orders._id", "else" : -1 } }, "_id" : 0 } }
""");
    }

    public override async Task Join_customers_orders_entities_same_entity_twice(bool async)
    {
        await base.Join_customers_orders_entities_same_entity_twice(async);

        AssertMql(
            """
Customers.{ "$lookup" : { "from" : "Orders", "localField" : "_id", "foreignField" : "CustomerID", "as" : "_lookup_Orders" } }, { "$unwind" : { "path" : "$_lookup_Orders", "preserveNullAndEmptyArrays" : false } }
""");
    }

    public override async Task Join_local_collection_int_closure_is_cached_correctly(bool async)
    {
        // Fails: Join shape not translated EF-X017
        await AssertTranslationFailed(() => base.Join_local_collection_int_closure_is_cached_correctly(async));

        AssertMql(
        );
    }

    public override async Task Join_local_string_closure_is_cached_correctly(bool async)
    {
#if EF11
        // Fails: Join against a parameter collection with a uint key conversion is not translated
        await AssertTranslationFailed(() => base.Join_local_string_closure_is_cached_correctly(async));
#else
        await base.Join_local_string_closure_is_cached_correctly(async);
#endif

        AssertMql();
    }

    public override async Task Join_local_bytes_closure_is_cached_correctly(bool async)
    {
        await base.Join_local_bytes_closure_is_cached_correctly(async);

        AssertMql();
    }

    public override async Task GroupJoin_customers_employees_shadow(bool async)
    {
        await base.GroupJoin_customers_employees_shadow(async);
        AssertMql(
            """
Customers.{ "$lookup" : { "from" : "Employees", "localField" : "City", "foreignField" : "City", "as" : "_lookup_Employee" } }, { "$unwind" : { "path" : "$_lookup_Employee", "preserveNullAndEmptyArrays" : false } }, { "$project" : { "Title" : "$_lookup_Employee.Title", "_id" : "$_lookup_Employee._id" } }
""");
    }

    public override async Task GroupJoin_customers_employees_subquery_shadow(bool async)
    {
        // Fails: Join/GroupJoin inner sub-query (filtered/ordered) not supported EF-X022
        await AssertTranslationFailed(() =>
            base.GroupJoin_customers_employees_subquery_shadow(async));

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

    public override async Task GroupJoin_customers_employees_subquery_shadow_take(bool async)
    {
        // Fails: Join/GroupJoin inner sub-query (filtered/ordered) not supported EF-X022
        await AssertTranslationFailed(() =>
            base.GroupJoin_customers_employees_subquery_shadow_take(async));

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

    public override async Task GroupJoin_projection(bool async)
    {
        await base.GroupJoin_projection(async);

        AssertMql(
            """
Customers.{ "$match" : { "_id" : { "$regularExpression" : { "pattern" : "^F", "options" : "s" } } } }, { "$lookup" : { "from" : "Orders", "localField" : "_id", "foreignField" : "CustomerID", "as" : "_lookup_Orders" } }, { "$unwind" : { "path" : "$_lookup_Orders", "preserveNullAndEmptyArrays" : false } }
""");
    }

    public override async Task GroupJoin_subquery_projection_outer_mixed(bool async)
    {
        // Fails: not a GroupJoin gap - the leading `from o0 in Orders.OrderBy(...).Take(1)` is an
        // uncorrelated cross-collection subquery SelectMany that fails translation before the GroupJoin is
        // reached. Same family as Join_customers_orders_with_subquery / SelectMany_correlated_subquery_take EF-X001
        await AssertTranslationFailed(() => base.GroupJoin_subquery_projection_outer_mixed(async));

        AssertMql(
        );
    }

#if EF9
    public override async Task GroupJoin_on_true_equal_true(bool async)
    {
        // Fails: same unflattened-GroupJoin projection gap as Unflattened_GroupJoin_composed above
        // (the raw group `g` is projected without a SelectMany/DefaultIfEmpty flatten or an aggregate). EF-X023
        await AssertTranslationFailed(() => base.GroupJoin_on_true_equal_true(async));

        AssertMql(
        );
    }

#endif

    // A translation refusal logs MQL only when the driver-LINQ fallback attempts the query first; NativeOnly refuses before that.
    private void AssertMqlLoggedByFallback(params string[] expected)
        => AssertMql(MongoSpecTestHelpers.IsNativeOnly ? [] : expected);

    private void AssertMql(params string[] expected)
        => Fixture.TestMqlLoggerFactory.AssertBaseline(expected);

    protected override void ClearLog()
        => Fixture.TestMqlLoggerFactory.Clear();

    protected new static Task AssertTranslationFailed(Func<Task> query)
        => MongoSpecTestHelpers.AssertNativeTranslationFailedAsync(query);
#if EF11

    public override async Task RightJoin_with_filtered_outer(bool async)
    {
        // Fails: not translated on EF11 (new EF11 test)
        await MongoAssert.AssertTranslationFailed(() => base.RightJoin_with_filtered_outer(async));
    }

    public override async Task FullJoin(bool async)
    {
        // Fails: not translated on EF11 (new EF11 test)
        await MongoAssert.AssertTranslationFailed(() => base.FullJoin(async));
    }

    public override async Task FullJoin_with_unmatched_rows_on_both_sides(bool async)
    {
        // Fails: not translated on EF11 (new EF11 test)
        await MongoAssert.AssertTranslationFailed(() => base.FullJoin_with_unmatched_rows_on_both_sides(async));
    }

    public override async Task FullJoin_with_custom_comparer_does_not_translate(bool async)
    {
        await base.FullJoin_with_custom_comparer_does_not_translate(async);

        AssertMql();
    }

#endif
}
