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

public class NorthwindCompiledQueryMongoTest : NorthwindCompiledQueryTestBase<NorthwindQueryMongoFixture<NoopModelCustomizer>>
{
    public NorthwindCompiledQueryMongoTest(
        NorthwindQueryMongoFixture<NoopModelCustomizer> fixture,
        ITestOutputHelper testOutputHelper)
        : base(fixture)
    {
        fixture.TestMqlLoggerFactory.Clear();
    }

    [ConditionalFact]
    public virtual void Check_all_tests_overridden()
        => TestHelpers.AssertAllMethodsOverridden(GetType());

    public override void DbSet_query()
    {
        base.DbSet_query();

        AssertMql(
            """
Customers.
""",
            //
            """
Customers.
""");
    }

    public override void DbSet_query_first()
    {
        base.DbSet_query_first();

        AssertMql(
            """
Customers.{ "$sort" : { "_id" : 1 } }, { "$limit" : 1 }
""");
    }

    public override void Query_ending_with_include()
    {
        base.Query_ending_with_include();
        AssertMql(
            """
Customers.{ "$lookup" : { "from" : "Orders", "localField" : "_id", "foreignField" : "CustomerID", "as" : "_lookup_Orders" } }
""",
            //
            """
Customers.{ "$lookup" : { "from" : "Orders", "localField" : "_id", "foreignField" : "CustomerID", "as" : "_lookup_Orders" } }
""");
    }

    public override void Untyped_context()
    {
        base.Untyped_context();

        AssertMql(
            """
Customers.
""",
            //
            """
Customers.
""");
    }

    public override void Query_with_single_parameter()
    {
        base.Query_with_single_parameter();

        AssertMql(
            """
Customers.{ "$match" : { "_id" : { "$eq" : "ALFKI" } } }
""",
            //
            """
Customers.{ "$match" : { "_id" : { "$eq" : "ANATR" } } }
""");
    }

    public override void First_query_with_single_parameter()
    {
        base.First_query_with_single_parameter();

        AssertMql(
            """
Customers.{ "$match" : { "_id" : { "$eq" : "ALFKI" } } }, { "$limit" : 1 }
""",
            //
            """
Customers.{ "$match" : { "_id" : { "$eq" : "ANATR" } } }, { "$limit" : 1 }
""");
    }

    public override void Query_with_two_parameters()
    {
        base.Query_with_two_parameters();

        AssertMql(
            """
Customers.{ "$match" : { "_id" : { "$eq" : "ALFKI" } } }
""",
            //
            """
Customers.{ "$match" : { "_id" : { "$eq" : "ANATR" } } }
""");
    }

    public override void Query_with_three_parameters()
    {
        base.Query_with_three_parameters();

        AssertMql(
            """
Customers.{ "$match" : { "_id" : { "$eq" : "ALFKI" } } }
""",
            //
            """
Customers.{ "$match" : { "_id" : { "$eq" : "ANATR" } } }
""");
    }

    public override void Query_with_contains()
    {
        base.Query_with_contains();

        AssertMql(
            """
Customers.{ "$match" : { "_id" : { "$in" : ["ALFKI"] } } }
""",
            //
            """
Customers.{ "$match" : { "_id" : { "$in" : ["ANATR"] } } }
""");
    }

    public override void Query_with_closure()
    {
        base.Query_with_closure();

        AssertMql(
            """
Customers.{ "$match" : { "_id" : { "$eq" : "ALFKI" } } }
""",
            //
            """
Customers.{ "$match" : { "_id" : { "$eq" : "ALFKI" } } }
""");
    }

    public override void Compiled_query_when_does_not_end_in_query_operator()
    {
        base.Compiled_query_when_does_not_end_in_query_operator();

        AssertMql(
            """
Customers.{ "$match" : { "_id" : { "$eq" : "ALFKI" } } }, { "$count" : "v" }
""");
    }

    public override async Task Compiled_query_with_max_parameters()
    {
        await base.Compiled_query_with_max_parameters();
        AssertMql(
            """
Customers.{ "$match" : { "$or" : [{ "_id" : { "$eq" : "ALFKI" } }, { "_id" : { "$eq" : "ANATR" } }, { "_id" : { "$eq" : "ANTON" } }, { "_id" : { "$eq" : "AROUT" } }, { "_id" : { "$eq" : "BERGS" } }, { "_id" : { "$eq" : "BLAUS" } }, { "_id" : { "$eq" : "BLONP" } }, { "_id" : { "$eq" : "BOLID" } }, { "_id" : { "$eq" : "BONAP" } }, { "_id" : { "$eq" : "BSBEV" } }, { "_id" : { "$eq" : "CACTU" } }, { "_id" : { "$eq" : "CENTC" } }, { "_id" : { "$eq" : "CHOPS" } }, { "_id" : { "$eq" : "CONSH" } }, { "_id" : { "$eq" : "RANDM" } }] } }
""",
            //
            """
Customers.{ "$match" : { "$or" : [{ "_id" : { "$eq" : "ALFKI" } }, { "_id" : { "$eq" : "ANATR" } }, { "_id" : { "$eq" : "ANTON" } }, { "_id" : { "$eq" : "AROUT" } }, { "_id" : { "$eq" : "BERGS" } }, { "_id" : { "$eq" : "BLAUS" } }, { "_id" : { "$eq" : "BLONP" } }, { "_id" : { "$eq" : "BOLID" } }, { "_id" : { "$eq" : "BONAP" } }, { "_id" : { "$eq" : "BSBEV" } }, { "_id" : { "$eq" : "CACTU" } }, { "_id" : { "$eq" : "CENTC" } }, { "_id" : { "$eq" : "CHOPS" } }, { "_id" : { "$eq" : "CONSH" } }, { "_id" : { "$eq" : "RANDM" } }] } }, { "$lookup" : { "from" : "Orders", "localField" : "_id", "foreignField" : "CustomerID", "as" : "_lookup_Orders" } }
""",
            //
            """
Customers.{ "$match" : { "$or" : [{ "_id" : { "$eq" : "ALFKI" } }, { "_id" : { "$eq" : "ANATR" } }, { "_id" : { "$eq" : "ANTON" } }, { "_id" : { "$eq" : "AROUT" } }, { "_id" : { "$eq" : "BERGS" } }, { "_id" : { "$eq" : "BLAUS" } }, { "_id" : { "$eq" : "BLONP" } }, { "_id" : { "$eq" : "BOLID" } }, { "_id" : { "$eq" : "BONAP" } }, { "_id" : { "$eq" : "BSBEV" } }, { "_id" : { "$eq" : "CACTU" } }, { "_id" : { "$eq" : "CENTC" } }, { "_id" : { "$eq" : "CHOPS" } }, { "_id" : { "$eq" : "CONSH" } }, { "_id" : { "$eq" : "RANDM" } }] } }, { "$count" : "v" }
""",
            //
            """
Customers.{ "$match" : { "$or" : [{ "_id" : { "$eq" : "ALFKI" } }, { "_id" : { "$eq" : "ANATR" } }, { "_id" : { "$eq" : "ANTON" } }, { "_id" : { "$eq" : "AROUT" } }, { "_id" : { "$eq" : "BERGS" } }, { "_id" : { "$eq" : "BLAUS" } }, { "_id" : { "$eq" : "BLONP" } }, { "_id" : { "$eq" : "BOLID" } }, { "_id" : { "$eq" : "BONAP" } }, { "_id" : { "$eq" : "BSBEV" } }, { "_id" : { "$eq" : "CACTU" } }, { "_id" : { "$eq" : "CENTC" } }, { "_id" : { "$eq" : "CHOPS" } }, { "_id" : { "$eq" : "CONSH" } }, { "_id" : { "$eq" : "RANDM" } }] } }
""",
            //
            """
Customers.{ "$match" : { "$or" : [{ "_id" : { "$eq" : "ALFKI" } }, { "_id" : { "$eq" : "ANATR" } }, { "_id" : { "$eq" : "ANTON" } }, { "_id" : { "$eq" : "AROUT" } }, { "_id" : { "$eq" : "BERGS" } }, { "_id" : { "$eq" : "BLAUS" } }, { "_id" : { "$eq" : "BLONP" } }, { "_id" : { "$eq" : "BOLID" } }, { "_id" : { "$eq" : "BONAP" } }, { "_id" : { "$eq" : "BSBEV" } }, { "_id" : { "$eq" : "CACTU" } }, { "_id" : { "$eq" : "CENTC" } }, { "_id" : { "$eq" : "CHOPS" } }, { "_id" : { "$eq" : "CONSH" } }, { "_id" : { "$eq" : "RANDM" } }] } }, { "$lookup" : { "from" : "Orders", "localField" : "_id", "foreignField" : "CustomerID", "as" : "_lookup_Orders" } }
""",
            //
            """
Customers.{ "$match" : { "$or" : [{ "_id" : { "$eq" : "ALFKI" } }, { "_id" : { "$eq" : "ANATR" } }, { "_id" : { "$eq" : "ANTON" } }, { "_id" : { "$eq" : "AROUT" } }, { "_id" : { "$eq" : "BERGS" } }, { "_id" : { "$eq" : "BLAUS" } }, { "_id" : { "$eq" : "BLONP" } }, { "_id" : { "$eq" : "BOLID" } }, { "_id" : { "$eq" : "BONAP" } }, { "_id" : { "$eq" : "BSBEV" } }, { "_id" : { "$eq" : "CACTU" } }, { "_id" : { "$eq" : "CENTC" } }, { "_id" : { "$eq" : "CHOPS" } }, { "_id" : { "$eq" : "CONSH" } }, { "_id" : { "$eq" : "RANDM" } }] } }, { "$count" : "v" }
""",
            //
            """
Customers.{ "$match" : { "$or" : [{ "_id" : { "$eq" : "ALFKI" } }, { "_id" : { "$eq" : "ANATR" } }, { "_id" : { "$eq" : "ANTON" } }, { "_id" : { "$eq" : "AROUT" } }, { "_id" : { "$eq" : "BERGS" } }, { "_id" : { "$eq" : "BLAUS" } }, { "_id" : { "$eq" : "BLONP" } }, { "_id" : { "$eq" : "BOLID" } }, { "_id" : { "$eq" : "BONAP" } }, { "_id" : { "$eq" : "BSBEV" } }, { "_id" : { "$eq" : "CACTU" } }, { "_id" : { "$eq" : "CENTC" } }, { "_id" : { "$eq" : "CHOPS" } }, { "_id" : { "$eq" : "CONSH" } }] } }, { "$count" : "v" }
""");
    }

    public override void Query_with_array_parameter()
    {
        base.Query_with_array_parameter();

        AssertMql(
            """
Customers.{ "$match" : { "_id" : { "$eq" : "ALFKI" } } }
""",
            //
            """
Customers.{ "$match" : { "_id" : { "$eq" : "ANATR" } } }
""");
    }

    public override async Task Query_with_array_parameter_async()
    {
        await base.Query_with_array_parameter_async();

        AssertMql(
            """
Customers.{ "$match" : { "_id" : { "$eq" : "ALFKI" } } }
""",
            //
            """
Customers.{ "$match" : { "_id" : { "$eq" : "ANATR" } } }
""");
    }

    // Fails: Cross-document navigation access issue EF-216
    //
    // The top-level expression is `<subquery1> + <subquery2>`, a BinaryExpression, and
    // MongoQueryTranslationPostprocessor.Process only calls ApplyProjection() on a top-level
    // ShapedQueryExpression. So neither sub-query's projection mapping is rewritten, and
    // MongoProjectionBindingRemovingExpressionVisitor.GetProjectionIndex throws a parameterless
    // InvalidOperationException ("was not flattened to a projection index"). Applying the projection to every shaped query in the
    // tree would likely make this query succeed; until then this pins the failure.
    public override void Multiple_queries()
    {
        var exception = Assert.Throws<InvalidOperationException>(() => base.Multiple_queries());

        // Asserts the message that GetProjectionIndex raises for an unflattened projection mapping; in particular,
        // this must not be the driver-LINQ bridge's "Unsupported cross-DbSet query" guard.
        Assert.Contains("was not flattened to a projection index", exception.Message);
        Assert.DoesNotContain("Unsupported cross-DbSet query", exception.Message);
    }

    public override void Compiled_query_when_using_member_on_context()
    {
        #if EF9 // XUnit assembly loading issue

        base.Compiled_query_when_using_member_on_context();

        AssertMql(
            """
Customers.{ "$match" : { "_id" : { "$regularExpression" : { "pattern" : "^A", "options" : "s" } } } }
""",
            //
            """
Customers.{ "$match" : { "_id" : { "$regularExpression" : { "pattern" : "^A", "options" : "s" } } } }
""");

        #endif
    }

    public override async Task First_query_with_cancellation_async()
    {
        await base.First_query_with_cancellation_async();

        AssertMql(
            """
Customers.{ "$match" : { "_id" : { "$eq" : "ALFKI" } } }, { "$limit" : 1 }
""",
            //
            """
Customers.{ "$match" : { "_id" : { "$eq" : "ANATR" } } }, { "$limit" : 1 }
""");
    }

    public override async Task DbSet_query_first_async()
    {
        await base.DbSet_query_first_async();

        AssertMql(
            """
Customers.{ "$sort" : { "_id" : 1 } }, { "$limit" : 1 }
""");
    }

    public override async Task First_query_with_single_parameter_async()
    {
        await base.First_query_with_single_parameter_async();

        AssertMql(
            """
Customers.{ "$match" : { "_id" : { "$eq" : "ALFKI" } } }, { "$limit" : 1 }
""",
            //
            """
Customers.{ "$match" : { "_id" : { "$eq" : "ANATR" } } }, { "$limit" : 1 }
""");
    }

    public override async Task Keyless_query_first_async()
    {
        await base.Keyless_query_first_async();

        AssertMql(
            """
Customers.{ "$sort" : { "CompanyName" : 1 } }, { "$limit" : 1 }
""");
    }

    public override async Task Query_with_closure_async_null()
    {
        await base.Query_with_closure_async_null();

        AssertMql(
            """
Customers.{ "$match" : { "_id" : { "$eq" : null } } }
""");
    }

    public override async Task Query_with_three_parameters_async()
    {
        await base.Query_with_three_parameters_async();

        AssertMql(
            """
Customers.{ "$match" : { "_id" : { "$eq" : "ALFKI" } } }
""",
            //
            """
Customers.{ "$match" : { "_id" : { "$eq" : "ANATR" } } }
""");
    }

    public override async Task Query_with_two_parameters_async()
    {
        await base.Query_with_two_parameters_async();

        AssertMql(
            """
Customers.{ "$match" : { "_id" : { "$eq" : "ALFKI" } } }
""",
            //
            """
Customers.{ "$match" : { "_id" : { "$eq" : "ANATR" } } }
""");
    }

    public override async Task Keyless_query_async()
    {
        await base.Keyless_query_async();

        AssertMql(
            """
Customers.
""",
            //
            """
Customers.
""");
    }

    public override async Task Query_with_single_parameter_async()
    {
        await base.Query_with_single_parameter_async();

        AssertMql(
            """
Customers.{ "$match" : { "_id" : { "$eq" : "ALFKI" } } }
""",
            //
            """
Customers.{ "$match" : { "_id" : { "$eq" : "ANATR" } } }
""");
    }

    public override void Keyless_query_first()
    {
        base.Keyless_query_first();

        AssertMql(
            """
Customers.{ "$sort" : { "CompanyName" : 1 } }, { "$limit" : 1 }
""");
    }

    public override void Query_with_closure_null()
    {
        base.Query_with_closure_null();

        AssertMql(
            """
Customers.{ "$match" : { "_id" : { "$eq" : null } } }
""");
    }

    public override async Task Query_with_closure_async()
    {
        await base.Query_with_closure_async();

        AssertMql(
            """
Customers.{ "$match" : { "_id" : { "$eq" : "ALFKI" } } }
""",
            //
            """
Customers.{ "$match" : { "_id" : { "$eq" : "ALFKI" } } }
""");
    }

    public override async Task Untyped_context_async()
    {
        await base.Untyped_context_async();

        AssertMql(
            """
Customers.
""",
            //
            """
Customers.
""");
    }

    public override async Task DbSet_query_async()
    {
        await base.DbSet_query_async();

        AssertMql(
            """
Customers.
""",
            //
            """
Customers.
""");
    }

    public override void Keyless_query()
    {
        base.Keyless_query();

        AssertMql(
            """
Customers.
""",
            //
            """
Customers.
""");
    }

    public override void Query_with_single_parameter_with_include()
    {
        base.Query_with_single_parameter_with_include();
        AssertMql(
            """
Customers.{ "$match" : { "_id" : { "$eq" : "ALFKI" } } }, { "$lookup" : { "from" : "Orders", "localField" : "_id", "foreignField" : "CustomerID", "as" : "_lookup_Orders" } }
""",
            //
            """
Customers.{ "$match" : { "_id" : { "$eq" : "ANATR" } } }, { "$lookup" : { "from" : "Orders", "localField" : "_id", "foreignField" : "CustomerID", "as" : "_lookup_Orders" } }
""");
    }

    private void AssertMql(params string[] expected)
        => Fixture.TestMqlLoggerFactory.AssertBaseline(expected);


#if EF11

    public override void Compiled_query_with_EF_Constant_throws()
    {
        base.Compiled_query_with_EF_Constant_throws();

        AssertMql();
    }

    public override void Compiled_query_with_EF_Parameter_throws()
    {
        base.Compiled_query_with_EF_Parameter_throws();

        AssertMql();
    }

#endif
}
