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
using Xunit.Sdk;

namespace MongoDB.EntityFrameworkCore.SpecificationTests.Query;

public class NorthwindQueryFiltersQueryMongoTest
    : NorthwindQueryFiltersQueryTestBase<NorthwindQueryMongoFixture<NorthwindQueryFiltersCustomizer>>
{
    public NorthwindQueryFiltersQueryMongoTest(
        NorthwindQueryMongoFixture<NorthwindQueryFiltersCustomizer> fixture,
        ITestOutputHelper testOutputHelper)
        : base(fixture)
    {
        fixture.TestMqlLoggerFactory.Clear();
    }

    [ConditionalFact]
    public virtual void Check_all_tests_overridden()
        => TestHelpers.AssertAllMethodsOverridden(GetType());

    public override async Task Count_query(bool async)
    {
        await base.Count_query(async);

        AssertMql(
            """
Customers.{ "$match" : { "CompanyName" : { "$regularExpression" : { "pattern" : "^B", "options" : "s" } } } }, { "$count" : "_v" }
""");
    }

    public override async Task Materialized_query(bool async)
    {
        await base.Materialized_query(async);

        AssertMql(
            """
Customers.{ "$match" : { "CompanyName" : { "$regularExpression" : { "pattern" : "^B", "options" : "s" } } } }
""");
    }

    public override async Task Find(bool async)
    {
        await base.Find(async);

        AssertMql(
            """
Customers.{ "$match" : { "CompanyName" : { "$regularExpression" : { "pattern" : "^B", "options" : "s" } } } }, { "$match" : { "_id" : "ALFKI" } }, { "$limit" : 1 }
""");
    }

    public override async Task Materialized_query_parameter(bool async)
    {
        await base.Materialized_query_parameter(async);

        AssertMql(
            """
Customers.{ "$match" : { "CompanyName" : { "$regularExpression" : { "pattern" : "^F", "options" : "s" } } } }
""");
    }

    public override async Task Materialized_query_parameter_new_context(bool async)
    {
        await base.Materialized_query_parameter_new_context(async);

        AssertMql(
            """
Customers.{ "$match" : { "CompanyName" : { "$regularExpression" : { "pattern" : "^B", "options" : "s" } } } }
""",
            //
            """
Customers.{ "$match" : { "CompanyName" : { "$regularExpression" : { "pattern" : "^T", "options" : "s" } } } }
""");
    }

    public override async Task Projection_query_parameter(bool async)
    {
        await base.Projection_query_parameter(async);

        AssertMql(
            """
Customers.{ "$match" : { "CompanyName" : { "$regularExpression" : { "pattern" : "^F", "options" : "s" } } } }, { "$project" : { "_v" : "$_id", "_id" : 0 } }
""");
    }

    public override async Task Projection_query(bool async)
    {
        await base.Projection_query(async);

        AssertMql(
            """
Customers.{ "$match" : { "CompanyName" : { "$regularExpression" : { "pattern" : "^B", "options" : "s" } } } }, { "$project" : { "_v" : "$_id", "_id" : 0 } }
""");
    }

    public override async Task Include_query(bool async)
    {
        await base.Include_query(async);
        AssertMql(
            """
Customers.{ "$match" : { "CompanyName" : { "$regularExpression" : { "pattern" : "^B", "options" : "s" } } } }, { "$lookup" : { "from" : "Orders", "localField" : "_id", "foreignField" : "CustomerID", "as" : "_lookup_Orders" } }
""");
    }

    public override async Task Include_query_opt_out(bool async)
    {
        await base.Include_query_opt_out(async);
        AssertMql(
            """
Customers.{ "$lookup" : { "from" : "Orders", "localField" : "_id", "foreignField" : "CustomerID", "as" : "_lookup_Orders" } }
""");
    }

    public override async Task Included_many_to_one_query(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216; on EF10 the query filter on the
        // $lookup target makes the join inner a filtered sub-query, which is not supported EF-X022
        await Assert.ThrowsAnyAsync<Exception>(() => base.Included_many_to_one_query(async));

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

    public override async Task Project_reference_that_itself_has_query_filter_with_another_reference(bool async)
    {
        await MongoSpecTestHelpers.AssertNativeTranslationFailedAsync(
            () => base.Project_reference_that_itself_has_query_filter_with_another_reference(async), typeof(ArgumentException));

        AssertMql(
        );
    }

    public override async Task Navs_query(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() => base.Navs_query(async));

        AssertMql(
);
    }

    public override void Compiled_query()
    {
        base.Compiled_query();

        AssertMql(
            """
Customers.{ "$match" : { "CompanyName" : { "$regularExpression" : { "pattern" : "^B", "options" : "s" } } } }, { "$match" : { "_id" : "BERGS" } }
""",
            //
            """
Customers.{ "$match" : { "CompanyName" : { "$regularExpression" : { "pattern" : "^B", "options" : "s" } } } }, { "$match" : { "_id" : "BLAUS" } }
""");
    }

    public override async Task Entity_Equality(bool async)
    {
#if EF10 || EF8 || EF9 || EF11
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: Entity equality issue EF-202; on EF10 the query filter on the $lookup target
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.Entity_Equality(async));
            return;
        }
#endif

        // On EF10 the query filter on the $lookup target makes the join inner a filtered scan, which the native
        // pipeline carries in the $lookup sub-pipeline; the base test checks the rows.
        await base.Entity_Equality(async);

        AssertMql(
            """
Orders.{ "$lookup" : { "from" : "Customers", "localField" : "CustomerID", "foreignField" : "_id", "pipeline" : [{ "$match" : { "CompanyName" : { "$regularExpression" : { "pattern" : "^B", "options" : "s" } } } }], "as" : "_lookup_Customer" } }, { "$set" : { "_lookup_Customer" : { "$arrayElemAt" : ["$_lookup_Customer", 0] } } }, { "$match" : { "_lookup_Customer" : { "$ne" : null }, "_lookup_Customer.CompanyName" : { "$ne" : null } } }
""");
    }

    public override async Task Client_eval(bool async)
    {
        // Fails: Does not throw expected unable to translate exception EF-X002
        await Assert.ThrowsAsync<ThrowsException>(() =>
            base.Client_eval(async));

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

    public override async Task Included_many_to_one_query2(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216; on EF10 the query filter on the
        // $lookup target makes the join inner a filtered sub-query, which is not supported EF-X022
        await Assert.ThrowsAnyAsync<Exception>(() => base.Included_many_to_one_query2(async));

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

    public override async Task Included_one_to_many_query_with_client_eval(bool async)
    {
        // Fails: Limited support on client evaluation EF-X003 (driver-LINQ mode throws a wrapped
        // ExpressionNotSupportedException); native-only mode rejects the shape outright.
        await Assert.ThrowsAnyAsync<System.Exception>(
            () => base.Included_one_to_many_query_with_client_eval(async));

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

    private void AssertMql(params string[] expected)
        => Fixture.TestMqlLoggerFactory.AssertBaseline(expected);

    protected new static Task AssertTranslationFailed(Func<Task> query)
        => MongoSpecTestHelpers.AssertNativeTranslationFailedAsync(query);
#if EF11

    public override async Task GroupBy_aggregate_through_filtered_navigation(bool async)
    {
        // Fails: not translated on EF11 (new EF11 test)
        await MongoAssert.AssertTranslationFailed(() => base.GroupBy_aggregate_through_filtered_navigation(async));
    }

    public override async Task GroupBy_aggregate_through_filtered_navigation_with_total(bool async)
    {
        // Fails: not translated on EF11 (new EF11 test)
        await MongoAssert.AssertTranslationFailed(() => base.GroupBy_aggregate_through_filtered_navigation_with_total(async));
    }

    public override async Task GroupBy_aggregate_through_filtered_navigation_ignore_query_filters(bool async)
    {
        // Fails: not translated on EF11 (new EF11 test)
        await MongoAssert.AssertTranslationFailed(() => base.GroupBy_aggregate_through_filtered_navigation_ignore_query_filters(async));
    }

#endif
}
