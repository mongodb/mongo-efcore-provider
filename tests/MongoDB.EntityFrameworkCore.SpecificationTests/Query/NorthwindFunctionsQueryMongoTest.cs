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

#if EF8 || EF9

using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.TestModels.Northwind;
using Microsoft.EntityFrameworkCore.TestUtilities;
using MongoDB.Driver.Linq;
using MongoDB.EntityFrameworkCore.Query.NativeTranslation;
#if !EF11
using Xunit.Abstractions;
#endif
using Xunit.Sdk;

namespace MongoDB.EntityFrameworkCore.SpecificationTests.Query;

public class NorthwindFunctionsQueryMongoTest : NorthwindFunctionsQueryTestBase<NorthwindQueryMongoFixture<NoopModelCustomizer>>
{
    public NorthwindFunctionsQueryMongoTest(
        NorthwindQueryMongoFixture<NoopModelCustomizer> fixture,
        ITestOutputHelper testOutputHelper)
        : base(fixture)
    {
        ClearLog();
    }

    [ConditionalFact]
    public virtual void Check_all_tests_overridden()
        => TestHelpers.AssertAllMethodsOverridden(GetType());

    public override async Task TimeSpan_Compare_to_simple_zero(bool async, bool compareTo)
    {
        // Copied from base because of Mongo Local date handling.
        var myDatetime = new DateTime(1998, 5, 4, 0, 0, 0, DateTimeKind.Utc);

        if (compareTo)
        {
            await AssertQuery(async, ss => ss.Set<Order>().Where(c => c.OrderDate!.Value.CompareTo(myDatetime) == 0));
            await AssertQuery(async, ss => ss.Set<Order>().Where(c => 0 != c.OrderDate!.Value.CompareTo(myDatetime)));
            await AssertQuery(async, ss => ss.Set<Order>().Where(c => c.OrderDate!.Value.CompareTo(myDatetime) > 0));
            await AssertQuery(async, ss => ss.Set<Order>().Where(c => 0 >= c.OrderDate!.Value.CompareTo(myDatetime)));
            await AssertQuery(async, ss => ss.Set<Order>().Where(c => 0 < c.OrderDate!.Value.CompareTo(myDatetime)));
            await AssertQuery(async, ss => ss.Set<Order>().Where(c => c.OrderDate!.Value.CompareTo(myDatetime) <= 0));

            AssertMql(
                """
Orders.{ "$match" : { "OrderDate" : { "$date" : "1998-05-04T00:00:00Z" } } }
""",
                //
                """
Orders.{ "$match" : { "OrderDate" : { "$ne" : { "$date" : "1998-05-04T00:00:00Z" } } } }
""",
                //
                """
Orders.{ "$match" : { "OrderDate" : { "$gt" : { "$date" : "1998-05-04T00:00:00Z" } } } }
""",
                //
                """
Orders.{ "$match" : { "OrderDate" : { "$lte" : { "$date" : "1998-05-04T00:00:00Z" } } } }
""",
                //
                """
Orders.{ "$match" : { "OrderDate" : { "$gt" : { "$date" : "1998-05-04T00:00:00Z" } } } }
""",
                //
                """
Orders.{ "$match" : { "OrderDate" : { "$lte" : { "$date" : "1998-05-04T00:00:00Z" } } } }
""");
        }
        else
        {
            await AssertQuery(async, ss => ss.Set<Order>().Where(c => DateTime.Compare(c.OrderDate!.Value, myDatetime) == 0));
            await AssertQuery(async, ss => ss.Set<Order>().Where(c => 0 != DateTime.Compare(c.OrderDate!.Value, myDatetime)));
            await AssertQuery(async, ss => ss.Set<Order>().Where(c => DateTime.Compare(c.OrderDate!.Value, myDatetime) > 0));
            await AssertQuery(async, ss => ss.Set<Order>().Where(c => 0 >= DateTime.Compare(c.OrderDate!.Value, myDatetime)));
            await AssertQuery(async, ss => ss.Set<Order>().Where(c => 0 < DateTime.Compare(c.OrderDate!.Value, myDatetime)));
            await AssertQuery(async, ss => ss.Set<Order>().Where(c => DateTime.Compare(c.OrderDate!.Value, myDatetime) <= 0));

            AssertMql(
                """
Orders.{ "$match" : { "OrderDate" : { "$date" : "1998-05-04T00:00:00Z" } } }
""",
                //
                """
Orders.{ "$match" : { "OrderDate" : { "$ne" : { "$date" : "1998-05-04T00:00:00Z" } } } }
""",
                //
                """
Orders.{ "$match" : { "OrderDate" : { "$gt" : { "$date" : "1998-05-04T00:00:00Z" } } } }
""",
                //
                """
Orders.{ "$match" : { "OrderDate" : { "$lte" : { "$date" : "1998-05-04T00:00:00Z" } } } }
""",
                //
                """
Orders.{ "$match" : { "OrderDate" : { "$gt" : { "$date" : "1998-05-04T00:00:00Z" } } } }
""",
                //
                """
Orders.{ "$match" : { "OrderDate" : { "$lte" : { "$date" : "1998-05-04T00:00:00Z" } } } }
""");
        }
    }

    public override async Task String_StartsWith_Literal(bool async)
    {
        await base.String_StartsWith_Literal(async);

        AssertMql(
            """
            Customers.{ "$match" : { "ContactName" : { "$regularExpression" : { "pattern" : "^M", "options" : "s" } } } }
            """);
    }

    public override async Task String_StartsWith_Parameter(bool async)
    {
        await base.String_StartsWith_Parameter(async);

        AssertMql(
            """
            Customers.{ "$match" : { "ContactName" : { "$regularExpression" : { "pattern" : "^M", "options" : "s" } } } }
            """);
    }

    public override async Task String_StartsWith_Identity(bool async)
    {
        await base.String_StartsWith_Identity(async);

        AssertMql(
            """
            Customers.{ "$match" : { "$expr" : { "$eq" : [{ "$indexOfCP" : ["$ContactName", "$ContactName"] }, 0] } } }
            """);
    }

    public override async Task String_StartsWith_Column(bool async)
    {
        await base.String_StartsWith_Column(async);

        AssertMql(
            """
            Customers.{ "$match" : { "$expr" : { "$eq" : [{ "$indexOfCP" : ["$ContactName", "$ContactName"] }, 0] } } }
            """);
    }

    public override async Task String_StartsWith_MethodCall(bool async)
    {
        await base.String_StartsWith_MethodCall(async);

        AssertMql(
            """
            Customers.{ "$match" : { "ContactName" : { "$regularExpression" : { "pattern" : "^M", "options" : "s" } } } }
            """);
    }

#if EF9
    public override async Task String_StartsWith_with_StringComparison_Ordinal(bool async)
    {
#if EF9
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: StartsWith/Contains/EndsWith Ordinal/OrdinalIgnoreCase issue EF-243
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.String_StartsWith_with_StringComparison_Ordinal(async));
            return;
        }
#endif

        await base.String_StartsWith_with_StringComparison_Ordinal(async);

        AssertMql(
            """
Customers.{ "$match" : { "CompanyName" : { "$regularExpression" : { "pattern" : "^Qu", "options" : "s" } } } }
""");
    }

    public override async Task String_StartsWith_with_StringComparison_OrdinalIgnoreCase(bool async)
    {
#if EF9
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: StartsWith/Contains/EndsWith Ordinal/OrdinalIgnoreCase issue EF-243
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.String_StartsWith_with_StringComparison_OrdinalIgnoreCase(async));
            return;
        }
#endif

        await base.String_StartsWith_with_StringComparison_OrdinalIgnoreCase(async);

        AssertMql(
            """
Customers.{ "$match" : { "CompanyName" : { "$regularExpression" : { "pattern" : "^Qu", "options" : "is" } } } }
""");
    }

    public override async Task String_StartsWith_with_StringComparison_unsupported(bool async)
    {
        // These are translated by the Mongo provider.
        await AssertQuery(async, ss => ss.Set<Customer>().Where(c => c.CompanyName.StartsWith("Qu", StringComparison.CurrentCulture)));
        await AssertQuery(async, ss => ss.Set<Customer>().Where(c => c.ContactName.StartsWith("m", StringComparison.CurrentCultureIgnoreCase)));

        // Fails: StartsWith/Contains/EndsWith Ordinal/OrdinalIgnoreCase issue EF-243
        await AssertTranslationFailed(() =>
            AssertQuery(async, ss => ss.Set<Customer>().Where(c => c.ContactName.StartsWith("M", StringComparison.InvariantCulture))));

        // Fails: StartsWith/Contains/EndsWith Ordinal/OrdinalIgnoreCase issue EF-243
        await AssertTranslationFailed(() =>
            AssertQuery(async, ss => ss.Set<Customer>().Where(c => c.ContactName.StartsWith("M", StringComparison.InvariantCultureIgnoreCase))));

        // The two Invariant refusals log MQL only when driver-LINQ attempts them (not under NativeOnly).
        if (MongoSpecTestHelpers.IsNativeOnly)
        {
            AssertMql(
                """
Customers.{ "$match" : { "CompanyName" : { "$regularExpression" : { "pattern" : "^Qu", "options" : "s" } } } }
""",
                //
                """
Customers.{ "$match" : { "ContactName" : { "$regularExpression" : { "pattern" : "^m", "options" : "is" } } } }
""");
            return;
        }

        AssertMql(
            """
Customers.{ "$match" : { "CompanyName" : { "$regularExpression" : { "pattern" : "^Qu", "options" : "s" } } } }
""",
            //
            """
Customers.{ "$match" : { "ContactName" : { "$regularExpression" : { "pattern" : "^m", "options" : "is" } } } }
""",
            //
            """
Customers.
""",
            //
            """
Customers.
""");
    }

#endif

    public override async Task String_EndsWith_Literal(bool async)
    {
        await base.String_EndsWith_Literal(async);

        AssertMql(
            """
Customers.{ "$match" : { "ContactName" : { "$regularExpression" : { "pattern" : "b\\z", "options" : "" } } } }
""");
    }

    public override async Task String_EndsWith_Parameter(bool async)
    {
        await base.String_EndsWith_Parameter(async);

        AssertMql(
            """
Customers.{ "$match" : { "ContactName" : { "$regularExpression" : { "pattern" : "b\\z", "options" : "" } } } }
""");
    }

    public override async Task String_EndsWith_Identity(bool async)
    {
        await base.String_EndsWith_Identity(async);

        AssertMql(
            """
            Customers.{ "$match" : { "$expr" : { "$let" : { "vars" : { "start" : { "$subtract" : [{ "$strLenCP" : "$ContactName" }, { "$strLenCP" : "$ContactName" }] } }, "in" : { "$and" : [{ "$gte" : ["$$start", 0] }, { "$eq" : [{ "$indexOfCP" : ["$ContactName", "$ContactName", "$$start"] }, "$$start"] }] } } } } }
            """);
    }

    public override async Task String_EndsWith_Column(bool async)
    {
        await base.String_EndsWith_Column(async);

        AssertMql(
            """
            Customers.{ "$match" : { "$expr" : { "$let" : { "vars" : { "start" : { "$subtract" : [{ "$strLenCP" : "$ContactName" }, { "$strLenCP" : "$ContactName" }] } }, "in" : { "$and" : [{ "$gte" : ["$$start", 0] }, { "$eq" : [{ "$indexOfCP" : ["$ContactName", "$ContactName", "$$start"] }, "$$start"] }] } } } } }
            """);
    }

    public override async Task String_EndsWith_MethodCall(bool async)
    {
        await base.String_EndsWith_MethodCall(async);

        AssertMql(
            """
Customers.{ "$match" : { "ContactName" : { "$regularExpression" : { "pattern" : "m\\z", "options" : "" } } } }
""");
    }

#if EF9
    public override async Task String_EndsWith_with_StringComparison_Ordinal(bool async)
    {
        await base.String_EndsWith_with_StringComparison_Ordinal(async);

        AssertMql(
            """
Customers.{ "$match" : { "ContactName" : { "$regularExpression" : { "pattern" : "DY\\z", "options" : "" } } } }
""");
    }

    public override async Task String_EndsWith_with_StringComparison_OrdinalIgnoreCase(bool async)
    {
        await base.String_EndsWith_with_StringComparison_OrdinalIgnoreCase(async);

        AssertMql(
            """
Customers.{ "$match" : { "ContactName" : { "$regularExpression" : { "pattern" : "DY\\z", "options" : "i" } } } }
""");
    }

    public override async Task String_EndsWith_with_StringComparison_unsupported(bool async)
    {
        // These are translated by the Mongo provider.
        await AssertQuery(async, ss => ss.Set<Customer>().Where(c => c.ContactName.EndsWith("e", StringComparison.CurrentCulture)));
        await AssertQuery(async, ss => ss.Set<Customer>().Where(c => c.ContactName.EndsWith("m", StringComparison.CurrentCultureIgnoreCase)));

        // Fails: StartsWith/Contains/EndsWith Ordinal/OrdinalIgnoreCase issue EF-243
        await AssertTranslationFailed(() =>
            AssertQuery(async, ss => ss.Set<Customer>().Where(c => c.ContactName.EndsWith("M", StringComparison.InvariantCulture))));

        // Fails: StartsWith/Contains/EndsWith Ordinal/OrdinalIgnoreCase issue EF-243
        await AssertTranslationFailed(() =>
            AssertQuery(async, ss => ss.Set<Customer>().Where(c => c.ContactName.EndsWith("M", StringComparison.InvariantCultureIgnoreCase))));

        // The two Invariant refusals log MQL only when driver-LINQ attempts them (not under NativeOnly).
        if (MongoSpecTestHelpers.IsNativeOnly)
        {
            AssertMql(
                """
Customers.{ "$match" : { "ContactName" : { "$regularExpression" : { "pattern" : "e\\z", "options" : "s" } } } }
""",
                //
                """
Customers.{ "$match" : { "ContactName" : { "$regularExpression" : { "pattern" : "m\\z", "options" : "is" } } } }
""");
            return;
        }

        AssertMql(
            """
Customers.{ "$match" : { "ContactName" : { "$regularExpression" : { "pattern" : "e$", "options" : "s" } } } }
""",
            //
            """
Customers.{ "$match" : { "ContactName" : { "$regularExpression" : { "pattern" : "m$", "options" : "is" } } } }
""",
            //
            """
Customers.
""",
            //
            """
Customers.
""");
    }

#endif

    public override async Task String_Contains_Literal(bool async)
    {
        await base.String_Contains_Literal(async);

        AssertMql(
            """
            Customers.{ "$match" : { "ContactName" : { "$regularExpression" : { "pattern" : "M", "options" : "s" } } } }
            """);
    }

    public override async Task String_Contains_Identity(bool async)
    {
        await base.String_Contains_Identity(async);

        AssertMql(
            """
            Customers.{ "$match" : { "$expr" : { "$gte" : [{ "$indexOfCP" : ["$ContactName", "$ContactName"] }, 0] } } }
            """);
    }

    public override async Task String_Contains_Column(bool async)
    {
        await base.String_Contains_Column(async);

#if EF9
        AssertMql(
            """
Customers.{ "$match" : { "$expr" : { "$gte" : [{ "$indexOfCP" : ["$CompanyName", "$ContactName"] }, 0] } } }
""");
#else
        AssertMql(
            """
            Customers.{ "$match" : { "$expr" : { "$gte" : [{ "$indexOfCP" : ["$ContactName", "$ContactName"] }, 0] } } }
            """);
#endif
    }

    public override async Task String_Contains_constant_with_whitespace(bool async)
    {
        await base.String_Contains_constant_with_whitespace(async);

        AssertMql(
            """
            Customers.{ "$match" : { "ContactName" : { "$regularExpression" : { "pattern" : "\\ \\ \\ \\ \\ ", "options" : "s" } } } }
            """);
    }

    public override async Task String_Contains_parameter_with_whitespace(bool async)
    {
        await base.String_Contains_parameter_with_whitespace(async);

        AssertMql(
            """
            Customers.{ "$match" : { "ContactName" : { "$regularExpression" : { "pattern" : "\\ \\ \\ \\ \\ ", "options" : "s" } } } }
            """);
    }

    public override async Task String_FirstOrDefault_MethodCall(bool async)
    {
#if EF8 || EF9
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: Translate String.FirstOrDefault and String.LastOrDefault issue EF-248
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.String_FirstOrDefault_MethodCall(async));
            return;
        }
#endif

        await base.String_FirstOrDefault_MethodCall(async);

        AssertMql(
"""
Customers.{ "$match" : { "$expr" : { "$eq" : [{ "$cond" : { "if" : { "$eq" : [{ "$ifNull" : ["$ContactName", null] }, null] }, "then" : null, "else" : { "$cond" : { "if" : { "$eq" : [{ "$strLenCP" : { "$ifNull" : ["$ContactName", ""] } }, 0] }, "then" : "\u0000", "else" : { "$substrCP" : [{ "$ifNull" : ["$ContactName", ""] }, 0, 1] } } } } }, { "$literal" : "A" }] } } }
""");
    }

    public override async Task String_LastOrDefault_MethodCall(bool async)
    {
#if EF8 || EF9
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: Translate String.FirstOrDefault and String.LastOrDefault issue EF-248
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.String_LastOrDefault_MethodCall(async));
            return;
        }
#endif

        await base.String_LastOrDefault_MethodCall(async);

        AssertMql(
"""
Customers.{ "$match" : { "$expr" : { "$eq" : [{ "$cond" : { "if" : { "$eq" : [{ "$ifNull" : ["$ContactName", null] }, null] }, "then" : null, "else" : { "$cond" : { "if" : { "$eq" : [{ "$strLenCP" : { "$ifNull" : ["$ContactName", ""] } }, 0] }, "then" : "\u0000", "else" : { "$substrCP" : [{ "$ifNull" : ["$ContactName", ""] }, { "$subtract" : [{ "$strLenCP" : { "$ifNull" : ["$ContactName", ""] } }, 1] }, 1] } } } } }, { "$literal" : "s" }] } } }
""");
    }

    public override async Task String_Contains_MethodCall(bool async)
    {
        await base.String_Contains_MethodCall(async);

        AssertMql(
            """
            Customers.{ "$match" : { "ContactName" : { "$regularExpression" : { "pattern" : "M", "options" : "s" } } } }
            """);
    }

    public override async Task String_Join_over_non_nullable_column(bool async)
    {
        // Fails: String.Join issue EF-245
        await AssertTranslationFailed(() => base.String_Join_over_non_nullable_column(async));

        AssertMqlLoggedByFallback(
            """
            Customers.
            """);
    }

    public override async Task String_Join_over_nullable_column(bool async)
    {
        // Fails: String.Join issue EF-245
        await AssertTranslationFailed(() => base.String_Join_over_nullable_column(async));

        AssertMqlLoggedByFallback(
            """
            Customers.
            """);
    }

    public override async Task String_Join_with_predicate(bool async)
    {
        // Fails: String.Join issue EF-245
        await AssertTranslationFailed(() => base.String_Join_with_predicate(async));

        AssertMqlLoggedByFallback(
            """
            Customers.
            """);
    }

    public override async Task String_Join_with_ordering(bool async)
    {
        // Fails: String.Join issue EF-245
        await AssertTranslationFailed(() => base.String_Join_with_ordering(async));

        AssertMqlLoggedByFallback(
            """
            Customers.
            """);
    }

#if EF9
    public override async Task String_Join_non_aggregate(bool async)
    {
#if EF9
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: String.Join issue EF-245
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.String_Join_non_aggregate(async));
            return;
        }
#endif

        await base.String_Join_non_aggregate(async);

        AssertMql(
            """
Customers.{ "$match" : { "$expr" : { "$eq" : [{ "$concat" : [{ "$ifNull" : ["$CompanyName", { "$literal" : "" }] }, { "$ifNull" : [{ "$literal" : "|" }, { "$literal" : "" }] }, { "$ifNull" : [{ "$literal" : "foo" }, { "$literal" : "" }] }, { "$ifNull" : [{ "$literal" : "|" }, { "$literal" : "" }] }, { "$ifNull" : [{ "$literal" : null }, { "$literal" : "" }] }, { "$ifNull" : [{ "$literal" : "|" }, { "$literal" : "" }] }, { "$ifNull" : [{ "$literal" : "bar" }, { "$literal" : "" }] }] }, { "$literal" : "Around the Horn|foo||bar" }] } } }
""");
    }

#endif

    public override async Task String_Concat(bool async)
    {
        // Fails: GroupBy issue EF-149
        await AssertTranslationFailed(() => base.String_Concat(async));

        AssertMqlLoggedByFallback(
            """
            Customers.
            """);
    }

    public override async Task String_Compare_simple_zero(bool async)
    {
        await base.String_Compare_simple_zero(async);

        AssertMql(
            """
Customers.{ "$match" : { "_id" : "AROUT" } }
""",
            //
            """
Customers.{ "$match" : { "_id" : { "$ne" : "AROUT" } } }
""",
            //
            """
Customers.{ "$match" : { "_id" : { "$gt" : "AROUT" } } }
""",
            //
            """
Customers.{ "$match" : { "_id" : { "$lte" : "AROUT" } } }
""",
            //
            """
Customers.{ "$match" : { "_id" : { "$gt" : "AROUT" } } }
""",
            //
            """
Customers.{ "$match" : { "_id" : { "$lte" : "AROUT" } } }
""");
    }

    public override async Task String_Compare_simple_one(bool async)
    {
       await base.String_Compare_simple_one(async);

       AssertMql(
           """
           Customers.{ "$match" : { "_id" : { "$gt" : "AROUT" } } }
           """,
           //
           """
           Customers.{ "$match" : { "_id" : { "$lt" : "AROUT" } } }
           """,
           //
           """
           Customers.{ "$match" : { "_id" : { "$lte" : "AROUT" } } }
           """,
           //
           """
           Customers.{ "$match" : { "_id" : { "$lte" : "AROUT" } } }
           """,
           //
           """
           Customers.{ "$match" : { "_id" : { "$gte" : "AROUT" } } }
           """,
           //
           """
           Customers.{ "$match" : { "_id" : { "$gte" : "AROUT" } } }
           """);
    }

    public override async Task String_compare_with_parameter(bool async)
    {
        await base.String_compare_with_parameter(async);

        AssertMql(
            """
Customers.{ "$match" : { "_id" : { "$gt" : "AROUT" } } }
""",
            //
            """
Customers.{ "$match" : { "_id" : { "$lt" : "AROUT" } } }
""",
            //
            """
Customers.{ "$match" : { "_id" : { "$lte" : "AROUT" } } }
""",
            //
            """
Customers.{ "$match" : { "_id" : { "$lte" : "AROUT" } } }
""",
            //
            """
Customers.{ "$match" : { "_id" : { "$gte" : "AROUT" } } }
""",
            //
            """
Customers.{ "$match" : { "_id" : { "$gte" : "AROUT" } } }
""");
    }

    public override async Task String_Compare_simple_more_than_one(bool async)
    {
        await base.String_Compare_simple_more_than_one(async);

        AssertMql(
            """
Customers.{ "$match" : { "$expr" : { "$eq" : [{ "$cmp" : ["$_id", "ALFKI"] }, 42] } } }
""",
            //
            """
Customers.{ "$match" : { "$expr" : { "$gt" : [{ "$cmp" : ["$_id", "ALFKI"] }, 42] } } }
""",
            //
            """
Customers.{ "$match" : { "$expr" : { "$gt" : [42, { "$cmp" : ["$_id", "ALFKI"] }] } } }
""");
    }

    public override async Task String_Compare_nested(bool async)
    {
        if (MongoSpecTestHelpers.IsNativeOnly)
        {
            // string.Compare(x, x.ToUpper()) needs $toUpper, which is never emitted natively (ASCII-only; D-TOUPPER), so those two
            // sub-queries are refused; the others run natively.
            await AssertQuery(async, ss => ss.Set<Customer>().Where(c => string.Compare(c.CustomerID, "M" + c.CustomerID) == 0), assertEmpty: true);
            await AssertTranslationFailed(() => AssertQuery(
                async, ss => ss.Set<Customer>().Where(c => 0 != string.Compare(c.CustomerID, c.CustomerID.ToUpper()))));
            await AssertQuery(async, ss => ss.Set<Customer>().Where(c => string.Compare(c.CustomerID, "ALFKI".Replace("ALF", c.CustomerID)) > 0), assertEmpty: true);
            await AssertQuery(async, ss => ss.Set<Customer>().Where(c => string.Compare(c.CustomerID, "M" + c.CustomerID) <= 0));
            await AssertTranslationFailed(() => AssertQuery(
                async, ss => ss.Set<Customer>().Where(c => 1 == string.Compare(c.CustomerID, c.CustomerID.ToUpper()))));
            await AssertQuery(async, ss => ss.Set<Customer>().Where(c => string.Compare(c.CustomerID, "ALFKI".Replace("ALF", c.CustomerID)) == -1));
            return;
        }

        await base.String_Compare_nested(async);

        AssertMql(
            """
Customers.{ "$match" : { "$expr" : { "$eq" : [{ "$cmp" : ["$_id", { "$concat" : ["M", "$_id"] }] }, 0] } } }
""",
            //
            """
Customers.{ "$match" : { "$expr" : { "$ne" : [0, { "$cmp" : ["$_id", { "$toUpper" : "$_id" }] }] } } }
""",
            //
            """
Customers.{ "$match" : { "$expr" : { "$gt" : [{ "$cmp" : ["$_id", { "$replaceAll" : { "input" : "ALFKI", "find" : "ALF", "replacement" : "$_id" } }] }, 0] } } }
""",
            //
            """
Customers.{ "$match" : { "$expr" : { "$gte" : [0, { "$cmp" : ["$_id", { "$concat" : ["M", "$_id"] }] }] } } }
""",
            //
            """
Customers.{ "$match" : { "$expr" : { "$eq" : [1, { "$cmp" : ["$_id", { "$toUpper" : "$_id" }] }] } } }
""",
            //
            """
Customers.{ "$match" : { "$expr" : { "$eq" : [{ "$cmp" : ["$_id", { "$replaceAll" : { "input" : "ALFKI", "find" : "ALF", "replacement" : "$_id" } }] }, -1] } } }
""");
    }

    public override async Task String_Compare_multi_predicate(bool async)
    {
        await base.String_Compare_multi_predicate(async);

        AssertMql(
            """
Customers.{ "$match" : { "_id" : { "$gte" : "ALFKI" } } }, { "$match" : { "_id" : { "$lt" : "CACTU" } } }
""",
            //
            """
Customers.{ "$match" : { "ContactTitle" : "Owner" } }, { "$match" : { "Country" : { "$ne" : "USA" } } }
""");
    }

    public override async Task String_Compare_to_simple_zero(bool async)
    {
        await base.String_Compare_to_simple_zero(async);

        AssertMql(
            """
Customers.{ "$match" : { "_id" : "AROUT" } }
""",
            //
            """
Customers.{ "$match" : { "_id" : { "$ne" : "AROUT" } } }
""",
            //
            """
Customers.{ "$match" : { "_id" : { "$gt" : "AROUT" } } }
""",
            //
            """
Customers.{ "$match" : { "_id" : { "$lte" : "AROUT" } } }
""",
            //
            """
Customers.{ "$match" : { "_id" : { "$gt" : "AROUT" } } }
""",
            //
            """
Customers.{ "$match" : { "_id" : { "$lte" : "AROUT" } } }
""");
    }

    public override async Task String_Compare_to_simple_one(bool async)
    {
        await base.String_Compare_to_simple_one(async);

        AssertMql(
            """
Customers.{ "$match" : { "_id" : { "$gt" : "AROUT" } } }
""",
            //
            """
Customers.{ "$match" : { "_id" : { "$lt" : "AROUT" } } }
""",
            //
            """
Customers.{ "$match" : { "_id" : { "$lte" : "AROUT" } } }
""",
            //
            """
Customers.{ "$match" : { "_id" : { "$lte" : "AROUT" } } }
""",
            //
            """
Customers.{ "$match" : { "_id" : { "$gte" : "AROUT" } } }
""",
            //
            """
Customers.{ "$match" : { "_id" : { "$gte" : "AROUT" } } }
""");
    }

    public override async Task String_compare_to_with_parameter(bool async)
    {
        await base.String_compare_to_with_parameter(async);

        AssertMql(
            """
Customers.{ "$match" : { "_id" : { "$gt" : "AROUT" } } }
""",
            //
            """
Customers.{ "$match" : { "_id" : { "$lt" : "AROUT" } } }
""",
            //
            """
Customers.{ "$match" : { "_id" : { "$lte" : "AROUT" } } }
""",
            //
            """
Customers.{ "$match" : { "_id" : { "$lte" : "AROUT" } } }
""",
            //
            """
Customers.{ "$match" : { "_id" : { "$gte" : "AROUT" } } }
""",
            //
            """
Customers.{ "$match" : { "_id" : { "$gte" : "AROUT" } } }
""");
    }

    public override async Task String_Compare_to_simple_more_than_one(bool async)
    {
        await base.String_Compare_to_simple_more_than_one(async);

        AssertMql(
            """
Customers.{ "$match" : { "$expr" : { "$eq" : [{ "$cmp" : ["$_id", "ALFKI"] }, 42] } } }
""",
            //
            """
Customers.{ "$match" : { "$expr" : { "$gt" : [{ "$cmp" : ["$_id", "ALFKI"] }, 42] } } }
""",
            //
            """
Customers.{ "$match" : { "$expr" : { "$gt" : [42, { "$cmp" : ["$_id", "ALFKI"] }] } } }
""");
    }

    public override async Task String_Compare_to_nested(bool async)
    {
        if (MongoSpecTestHelpers.IsNativeOnly)
        {
            // See String_Compare_nested: the two ToUpper sub-queries are refused (D-TOUPPER).
            await AssertQuery(async, ss => ss.Set<Customer>().Where(c => c.CustomerID.CompareTo("M" + c.CustomerID) != 0));
            await AssertTranslationFailed(() => AssertQuery(
                async, ss => ss.Set<Customer>().Where(c => 0 == c.CustomerID.CompareTo(c.CustomerID.ToUpper()))));
            await AssertQuery(async, ss => ss.Set<Customer>().Where(c => c.CustomerID.CompareTo("AROUT".Replace("OUT", c.CustomerID)) > 0));
            await AssertQuery(async, ss => ss.Set<Customer>().Where(c => c.CustomerID.CompareTo("M" + c.CustomerID) <= 0));
            await AssertTranslationFailed(() => AssertQuery(
                async, ss => ss.Set<Customer>().Where(c => 1 == c.CustomerID.CompareTo(c.CustomerID.ToUpper()))));
            await AssertQuery(async, ss => ss.Set<Customer>().Where(c => c.CustomerID.CompareTo("AROUT".Replace("OUT", c.CustomerID)) == -1));
            return;
        }

        await base.String_Compare_to_nested(async);

        AssertMql(
            """
Customers.{ "$match" : { "$expr" : { "$ne" : [{ "$cmp" : ["$_id", { "$concat" : ["M", "$_id"] }] }, 0] } } }
""",
            //
            """
Customers.{ "$match" : { "$expr" : { "$eq" : [0, { "$cmp" : ["$_id", { "$toUpper" : "$_id" }] }] } } }
""",
            //
            """
Customers.{ "$match" : { "$expr" : { "$gt" : [{ "$cmp" : ["$_id", { "$replaceAll" : { "input" : "AROUT", "find" : "OUT", "replacement" : "$_id" } }] }, 0] } } }
""",
            //
            """
Customers.{ "$match" : { "$expr" : { "$gte" : [0, { "$cmp" : ["$_id", { "$concat" : ["M", "$_id"] }] }] } } }
""",
            //
            """
Customers.{ "$match" : { "$expr" : { "$eq" : [1, { "$cmp" : ["$_id", { "$toUpper" : "$_id" }] }] } } }
""",
            //
            """
Customers.{ "$match" : { "$expr" : { "$eq" : [{ "$cmp" : ["$_id", { "$replaceAll" : { "input" : "AROUT", "find" : "OUT", "replacement" : "$_id" } }] }, -1] } } }
""");
    }

    public override async Task String_Compare_to_multi_predicate(bool async)
    {
        await base.String_Compare_to_multi_predicate(async);

        AssertMql(
            """
Customers.{ "$match" : { "_id" : { "$gte" : "ALFKI" } } }, { "$match" : { "_id" : { "$lt" : "CACTU" } } }
""",
            //
            """
Customers.{ "$match" : { "ContactTitle" : "Owner" } }, { "$match" : { "Country" : { "$ne" : "USA" } } }
""");
    }

    public override async Task DateTime_Compare_to_simple_zero(bool async, bool compareTo)
    {
        // Copied from base because of Mongo Local date handling.
        var myDatetime = new DateTime(1998, 5, 4, 0, 0, 0, DateTimeKind.Utc);

        if (compareTo)
        {
            await AssertQuery(
                async,
                ss => ss.Set<Order>().Where(c => c.OrderDate!.Value.CompareTo(myDatetime) == 0));

            await AssertQuery(
                async,
                ss => ss.Set<Order>().Where(c => 0 != c.OrderDate!.Value.CompareTo(myDatetime)));

            await AssertQuery(
                async,
                ss => ss.Set<Order>().Where(c => c.OrderDate!.Value.CompareTo(myDatetime) > 0));

            await AssertQuery(
                async,
                ss => ss.Set<Order>().Where(c => 0 >= c.OrderDate!.Value.CompareTo(myDatetime)));

            await AssertQuery(
                async,
                ss => ss.Set<Order>().Where(c => 0 < c.OrderDate!.Value.CompareTo(myDatetime)));

            await AssertQuery(
                async,
                ss => ss.Set<Order>().Where(c => c.OrderDate!.Value.CompareTo(myDatetime) <= 0));

            AssertMql(
                """
Orders.{ "$match" : { "OrderDate" : { "$date" : "1998-05-04T00:00:00Z" } } }
""",
                //
                """
Orders.{ "$match" : { "OrderDate" : { "$ne" : { "$date" : "1998-05-04T00:00:00Z" } } } }
""",
                //
                """
Orders.{ "$match" : { "OrderDate" : { "$gt" : { "$date" : "1998-05-04T00:00:00Z" } } } }
""",
                //
                """
Orders.{ "$match" : { "OrderDate" : { "$lte" : { "$date" : "1998-05-04T00:00:00Z" } } } }
""",
                //
                """
Orders.{ "$match" : { "OrderDate" : { "$gt" : { "$date" : "1998-05-04T00:00:00Z" } } } }
""",
                //
                """
Orders.{ "$match" : { "OrderDate" : { "$lte" : { "$date" : "1998-05-04T00:00:00Z" } } } }
""");
        }
        else
        {
            await AssertQuery(async, ss => ss.Set<Order>().Where(c => DateTime.Compare(c.OrderDate!.Value, myDatetime) == 0));
            await AssertQuery(async, ss => ss.Set<Order>().Where(c => 0 != DateTime.Compare(c.OrderDate!.Value, myDatetime)));
            await AssertQuery(async, ss => ss.Set<Order>().Where(c => DateTime.Compare(c.OrderDate!.Value, myDatetime) > 0));
            await AssertQuery(async, ss => ss.Set<Order>().Where(c => 0 >= DateTime.Compare(c.OrderDate!.Value, myDatetime)));
            await AssertQuery(async, ss => ss.Set<Order>().Where(c => 0 < DateTime.Compare(c.OrderDate!.Value, myDatetime)));
            await AssertQuery(async, ss => ss.Set<Order>().Where(c => DateTime.Compare(c.OrderDate!.Value, myDatetime) <= 0));

            AssertMql(
                """
Orders.{ "$match" : { "OrderDate" : { "$date" : "1998-05-04T00:00:00Z" } } }
""",
                //
                """
Orders.{ "$match" : { "OrderDate" : { "$ne" : { "$date" : "1998-05-04T00:00:00Z" } } } }
""",
                //
                """
Orders.{ "$match" : { "OrderDate" : { "$gt" : { "$date" : "1998-05-04T00:00:00Z" } } } }
""",
                //
                """
Orders.{ "$match" : { "OrderDate" : { "$lte" : { "$date" : "1998-05-04T00:00:00Z" } } } }
""",
                //
                """
Orders.{ "$match" : { "OrderDate" : { "$gt" : { "$date" : "1998-05-04T00:00:00Z" } } } }
""",
                //
                """
Orders.{ "$match" : { "OrderDate" : { "$lte" : { "$date" : "1998-05-04T00:00:00Z" } } } }
""");
        }
    }

    public override async Task Int_Compare_to_simple_zero(bool async)
    {
        await base.Int_Compare_to_simple_zero(async);

        AssertMql(
            """
Orders.{ "$match" : { "_id" : 10250 } }
""",
            //
            """
Orders.{ "$match" : { "_id" : { "$ne" : 10250 } } }
""",
            //
            """
Orders.{ "$match" : { "_id" : { "$gt" : 10250 } } }
""",
            //
            """
Orders.{ "$match" : { "_id" : { "$lte" : 10250 } } }
""",
            //
            """
Orders.{ "$match" : { "_id" : { "$gt" : 10250 } } }
""",
            //
            """
Orders.{ "$match" : { "_id" : { "$lte" : 10250 } } }
""");
    }

    public override async Task Where_math_abs1(bool async)
    {
        await base.Where_math_abs1(async);

        AssertMql(
            """
            Products.{ "$match" : { "$expr" : { "$gt" : [{ "$abs" : "$_id" }, 10] } } }
            """);
    }

    public override async Task Where_math_abs2(bool async)
    {
        await base.Where_math_abs2(async);

        AssertMql(
            """
OrderDetails.{ "$match" : { "UnitPrice" : { "$lt" : { "$numberDecimal" : "7" } } } }, { "$match" : { "$expr" : { "$gt" : [{ "$toInt" : { "$abs" : "$Quantity" } }, 10] } } }
""");
    }

    public override async Task Where_math_abs3(bool async)
    {
        await base.Where_math_abs3(async);

        AssertMql(
            """
OrderDetails.{ "$match" : { "Quantity" : { "$lt" : 5 } } }, { "$match" : { "$expr" : { "$gt" : [{ "$abs" : "$UnitPrice" }, { "$numberDecimal" : "10" }] } } }
""");
    }

    public override async Task Where_math_abs_uncorrelated(bool async)
    {
        await base.Where_math_abs_uncorrelated(async);

        AssertMql(
            """
OrderDetails.{ "$match" : { "UnitPrice" : { "$lt" : { "$numberDecimal" : "7" } } } }, { "$match" : { "_id.ProductID" : { "$gt" : 10 } } }
""");
    }

    public override async Task Where_math_ceiling1(bool async)
    {
        await base.Where_math_ceiling1(async);

        AssertMql(
            """
OrderDetails.{ "$match" : { "UnitPrice" : { "$lt" : { "$numberDecimal" : "7" } } } }, { "$match" : { "$expr" : { "$gt" : [{ "$ceil" : "$Discount" }, 0.0] } } }
""");
    }

    public override async Task Where_math_ceiling2(bool async)
    {
        await base.Where_math_ceiling2(async);

        AssertMql(
            """
OrderDetails.{ "$match" : { "Quantity" : { "$lt" : 5 } } }, { "$match" : { "$expr" : { "$gt" : [{ "$ceil" : "$UnitPrice" }, { "$numberDecimal" : "10" }] } } }
""");
    }

    public override async Task Where_math_floor(bool async)
    {
        await base.Where_math_floor(async);

        AssertMql(
            """
OrderDetails.{ "$match" : { "Quantity" : { "$lt" : 5 } } }, { "$match" : { "$expr" : { "$gt" : [{ "$floor" : "$UnitPrice" }, { "$numberDecimal" : "10" }] } } }
""");
    }

    public override async Task Where_math_power(bool async)
    {
        await base.Where_math_power(async);

        AssertMql(
            """
            OrderDetails.{ "$match" : { "$expr" : { "$gt" : [{ "$pow" : ["$Discount", 3.0] }, 0.004999999888241291] } } }
            """);
    }

    public override async Task Where_math_square(bool async)
    {
        await base.Where_math_square(async);

        AssertMql(
            """
            OrderDetails.{ "$match" : { "$expr" : { "$gt" : [{ "$pow" : ["$Discount", 2.0] }, 0.05000000074505806] } } }
            """);
    }

    public override async Task Where_math_round(bool async)
    {
        await base.Where_math_round(async);

        AssertMql(
            """
OrderDetails.{ "$match" : { "Quantity" : { "$lt" : 5 } } }, { "$match" : { "$expr" : { "$gt" : [{ "$round" : "$UnitPrice" }, { "$numberDecimal" : "10" }] } } }
""");
    }

    public override async Task Sum_over_round_works_correctly_in_projection(bool async)
    {
        // Fails: Subquery selection EF-X001
        await AssertTranslationFailed(() => base.Sum_over_round_works_correctly_in_projection(async));

        AssertMql(
        );
    }

    public override async Task Sum_over_round_works_correctly_in_projection_2(bool async)
    {
        // Fails: Subquery selection EF-X001
        await AssertTranslationFailed(() => base.Sum_over_round_works_correctly_in_projection_2(async));

        AssertMql(
        );
    }

    public override async Task Sum_over_truncate_works_correctly_in_projection(bool async)
    {
        // Fails: Subquery selection EF-X001
        await AssertTranslationFailed(() => base.Sum_over_truncate_works_correctly_in_projection(async));

        AssertMql(
        );
    }

    public override async Task Sum_over_truncate_works_correctly_in_projection_2(bool async)
    {
        // Fails: Subquery selection EF-X001
        await AssertTranslationFailed(() => base.Sum_over_truncate_works_correctly_in_projection_2(async));

        AssertMql(
        );
    }

    public override async Task Select_math_round_int(bool async)
    {
        await base.Select_math_round_int(async);

        AssertMql(
            """
            Orders.{ "$match" : { "_id" : { "$lt" : 10250 } } }, { "$project" : { "A" : { "$round" : "$_id" }, "_id" : 0 } }
            """);
    }

    public override async Task Select_math_truncate_int(bool async)
    {
        await base.Select_math_truncate_int(async);

        AssertMql(
            """
            Orders.{ "$match" : { "_id" : { "$lt" : 10250 } } }, { "$project" : { "A" : { "$trunc" : "$_id" }, "_id" : 0 } }
            """);
    }

    public override async Task Where_math_round2(bool async)
    {
        await base.Where_math_round2(async);

        AssertMql(
            """
            OrderDetails.{ "$match" : { "$expr" : { "$gt" : [{ "$round" : ["$UnitPrice", 2] }, { "$numberDecimal" : "100" }] } } }
            """);
    }

    public override async Task Where_math_truncate(bool async)
    {
        await base.Where_math_truncate(async);

        AssertMql(
            """
OrderDetails.{ "$match" : { "Quantity" : { "$lt" : 5 } } }, { "$match" : { "$expr" : { "$gt" : [{ "$trunc" : "$UnitPrice" }, { "$numberDecimal" : "10" }] } } }
""");
    }

    public override async Task Where_math_exp(bool async)
    {
        await base.Where_math_exp(async);

        AssertMql(
            """
OrderDetails.{ "$match" : { "_id.OrderID" : 11077 } }, { "$match" : { "$expr" : { "$gt" : [{ "$exp" : "$Discount" }, 1.0] } } }
""");
    }

    public override async Task Where_math_log10(bool async)
    {
        await base.Where_math_log10(async);

        AssertMql(
            """
OrderDetails.{ "$match" : { "_id.OrderID" : 11077, "Discount" : { "$gt" : 0.0 } } }, { "$match" : { "$expr" : { "$lt" : [{ "$log10" : "$Discount" }, 0.0] } } }
""");
    }

    public override async Task Where_math_log(bool async)
    {
        await base.Where_math_log(async);

        AssertMql(
            """
OrderDetails.{ "$match" : { "_id.OrderID" : 11077, "Discount" : { "$gt" : 0.0 } } }, { "$match" : { "$expr" : { "$lt" : [{ "$ln" : "$Discount" }, 0.0] } } }
""");
    }

    public override async Task Where_math_log_new_base(bool async)
    {
        await base.Where_math_log_new_base(async);

#if EF9
        AssertMql(
            """
OrderDetails.{ "$match" : { "_id.OrderID" : 11077, "Discount" : { "$gt" : 0.0 } } }, { "$match" : { "$expr" : { "$lt" : [{ "$log" : ["$Discount", 7.0] }, -1.0] } } }
""");
#else
        AssertMql(
            """
OrderDetails.{ "$match" : { "_id.OrderID" : 11077, "Discount" : { "$gt" : 0.0 } } }, { "$match" : { "$expr" : { "$lt" : [{ "$log" : ["$Discount", 7.0] }, 0.0] } } }
""");
#endif
    }

    public override async Task Where_math_sqrt(bool async)
    {
        await base.Where_math_sqrt(async);

        AssertMql(
            """
OrderDetails.{ "$match" : { "_id.OrderID" : 11077 } }, { "$match" : { "$expr" : { "$gt" : [{ "$sqrt" : "$Discount" }, 0.0] } } }
""");
    }

    public override async Task Where_math_acos(bool async)
    {
        await base.Where_math_acos(async);

        AssertMql(
            """
OrderDetails.{ "$match" : { "_id.OrderID" : 11077 } }, { "$match" : { "$expr" : { "$gt" : [{ "$acos" : { "$toDouble" : "$Discount" } }, 1.0] } } }
""");
    }

    public override async Task Where_math_asin(bool async)
    {
        await base.Where_math_asin(async);

        AssertMql(
            """
OrderDetails.{ "$match" : { "_id.OrderID" : 11077 } }, { "$match" : { "$expr" : { "$gt" : [{ "$asin" : { "$toDouble" : "$Discount" } }, 0.0] } } }
""");
    }

    public override async Task Where_math_atan(bool async)
    {
        await base.Where_math_atan(async);

        AssertMql(
            """
OrderDetails.{ "$match" : { "_id.OrderID" : 11077 } }, { "$match" : { "$expr" : { "$gt" : [{ "$atan" : { "$toDouble" : "$Discount" } }, 0.0] } } }
""");
    }

    public override async Task Where_math_atan2(bool async)
    {
        await base.Where_math_atan2(async);

        AssertMql(
            """
OrderDetails.{ "$match" : { "_id.OrderID" : 11077 } }, { "$match" : { "$expr" : { "$gt" : [{ "$atan2" : [{ "$toDouble" : "$Discount" }, 1.0] }, 0.0] } } }
""");
    }

    public override async Task Where_math_cos(bool async)
    {
        await base.Where_math_cos(async);

        AssertMql(
            """
OrderDetails.{ "$match" : { "_id.OrderID" : 11077 } }, { "$match" : { "$expr" : { "$gt" : [{ "$cos" : { "$toDouble" : "$Discount" } }, 0.0] } } }
""");
    }

    public override async Task Where_math_sin(bool async)
    {
        await base.Where_math_sin(async);

        AssertMql(
            """
OrderDetails.{ "$match" : { "_id.OrderID" : 11077 } }, { "$match" : { "$expr" : { "$gt" : [{ "$sin" : { "$toDouble" : "$Discount" } }, 0.0] } } }
""");
    }

    public override async Task Where_math_tan(bool async)
    {
        await base.Where_math_tan(async);

        AssertMql(
            """
OrderDetails.{ "$match" : { "_id.OrderID" : 11077 } }, { "$match" : { "$expr" : { "$gt" : [{ "$tan" : { "$toDouble" : "$Discount" } }, 0.0] } } }
""");
    }

    public override async Task Where_math_sign(bool async)
    {
#if EF8 || EF9
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: Math.Sign mapping issue EF-239
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.Where_math_sign(async));
            return;
        }
#endif

        await base.Where_math_sign(async);

        AssertMql(
"""
OrderDetails.{ "$match" : { "$and" : [{ "_id.OrderID" : { "$eq" : 11077 } }, { "$expr" : { "$gt" : [{ "$switch" : { "branches" : [{ "case" : { "$gt" : ["$Discount", 0] }, "then" : 1 }, { "case" : { "$lt" : ["$Discount", 0] }, "then" : -1 }], "default" : 0 } }, 0] } }] } }
""");
    }

    public override async Task Where_math_min(bool async)
    {
#if EF8 || EF9
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: Math.Min/Math.Max mapping issue EF-238
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.Where_math_min(async));
            return;
        }
#endif

        await base.Where_math_min(async);

        AssertMql(
"""
OrderDetails.{ "$match" : { "$and" : [{ "_id.OrderID" : { "$eq" : 11077 } }, { "$expr" : { "$eq" : [{ "$min" : ["$_id.OrderID", "$_id.ProductID"] }, "$_id.ProductID"] } }] } }
""");
    }

#if EF9
    public override async Task Where_math_min_nested(bool async)
    {
#if EF9
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: Math.Min/Math.Max mapping issue EF-238
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.Where_math_min_nested(async));
            return;
        }
#endif

        await base.Where_math_min_nested(async);

        AssertMql(
"""
OrderDetails.{ "$match" : { "$and" : [{ "_id.OrderID" : { "$eq" : 11077 } }, { "$expr" : { "$eq" : [{ "$min" : ["$_id.OrderID", { "$min" : ["$_id.ProductID", 99999] }] }, "$_id.ProductID"] } }] } }
""");
    }

    public override async Task Where_math_min_nested_twice(bool async)
    {
#if EF9
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: Math.Min/Math.Max mapping issue EF-238
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.Where_math_min_nested_twice(async));
            return;
        }
#endif

        await base.Where_math_min_nested_twice(async);

        AssertMql(
"""
OrderDetails.{ "$match" : { "$and" : [{ "_id.OrderID" : { "$eq" : 11077 } }, { "$expr" : { "$eq" : [{ "$min" : [{ "$min" : [99999, { "$min" : ["$_id.OrderID", 99998] }] }, "$_id.ProductID"] }, "$_id.ProductID"] } }] } }
""");
    }

#endif

    public override async Task Where_math_max(bool async)
    {
#if EF8 || EF9
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: Math.Min/Math.Max mapping issue EF-238
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.Where_math_max(async));
            return;
        }
#endif

        await base.Where_math_max(async);

        AssertMql(
"""
OrderDetails.{ "$match" : { "$and" : [{ "_id.OrderID" : { "$eq" : 11077 } }, { "$expr" : { "$eq" : [{ "$max" : ["$_id.OrderID", "$_id.ProductID"] }, "$_id.OrderID"] } }] } }
""");
    }

#if EF9
    public override async Task Where_math_max_nested(bool async)
    {
#if EF9
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: Math.Min/Math.Max mapping issue EF-238
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.Where_math_max_nested(async));
            return;
        }
#endif

        await base.Where_math_max_nested(async);

        AssertMql(
"""
OrderDetails.{ "$match" : { "$and" : [{ "_id.OrderID" : { "$eq" : 11077 } }, { "$expr" : { "$eq" : [{ "$max" : ["$_id.OrderID", { "$max" : ["$_id.ProductID", 1] }] }, "$_id.OrderID"] } }] } }
""");
    }

    public override async Task Where_math_max_nested_twice(bool async)
    {
#if EF9
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: Math.Min/Math.Max mapping issue EF-238
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.Where_math_max_nested_twice(async));
            return;
        }
#endif

        await base.Where_math_max_nested_twice(async);

        AssertMql(
"""
OrderDetails.{ "$match" : { "$and" : [{ "_id.OrderID" : { "$eq" : 11077 } }, { "$expr" : { "$eq" : [{ "$max" : [{ "$max" : [1, { "$max" : ["$_id.OrderID", 2] }] }, "$_id.ProductID"] }, "$_id.OrderID"] } }] } }
""");
    }

#endif

    public override async Task Where_math_degrees(bool async)
    {
#if EF8 || EF9
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: Double.RadiansToDegrees and Double.DegreesToRadians mapping issue EF-240
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.Where_math_degrees(async));
            return;
        }
#endif

        await base.Where_math_degrees(async);

        AssertMql(
"""
OrderDetails.{ "$match" : { "$and" : [{ "_id.OrderID" : { "$eq" : 11077 } }, { "$expr" : { "$gt" : [{ "$radiansToDegrees" : "$Discount" }, 0.0] } }] } }
""");
    }

    public override async Task Where_math_radians(bool async)
    {
#if EF8 || EF9
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: Double.RadiansToDegrees and Double.DegreesToRadians mapping issue EF-240
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.Where_math_radians(async));
            return;
        }
#endif

        await base.Where_math_radians(async);

        AssertMql(
"""
OrderDetails.{ "$match" : { "$and" : [{ "_id.OrderID" : { "$eq" : 11077 } }, { "$expr" : { "$gt" : [{ "$degreesToRadians" : "$Discount" }, 0.0] } }] } }
""");
    }

    public override async Task Where_mathf_abs1(bool async)
    {
#if EF8 || EF9
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: MathF mapping issue EF-237
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.Where_mathf_abs1(async));
            return;
        }
#endif

        await base.Where_mathf_abs1(async);

        AssertMql(
"""
Products.{ "$match" : { "$expr" : { "$gt" : [{ "$abs" : "$_id" }, 10.0] } } }
""");
    }

    public override async Task Where_mathf_ceiling1(bool async)
    {
#if EF8 || EF9
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: MathF mapping issue EF-237
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.Where_mathf_ceiling1(async));
            return;
        }
#endif

        await base.Where_mathf_ceiling1(async);

        AssertMql(
"""
OrderDetails.{ "$match" : { "$and" : [{ "UnitPrice" : { "$lt" : { "$numberDecimal" : "7" } } }, { "$expr" : { "$gt" : [{ "$ceil" : "$Discount" }, 0.0] } }] } }
""");
    }

    public override async Task Where_mathf_floor(bool async)
    {
        // Fails: MathF mapping issue EF-237
        await AssertTranslationFailed(() =>
            base.Where_mathf_floor(async));

        AssertMqlLoggedByFallback(
            """
            OrderDetails.
            """);
    }

    public override async Task Where_mathf_power(bool async)
    {
#if EF8 || EF9
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: MathF mapping issue EF-237
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.Where_mathf_power(async));
            return;
        }
#endif

        await base.Where_mathf_power(async);

        AssertMql(
"""
OrderDetails.{ "$match" : { "$expr" : { "$gt" : [{ "$pow" : ["$Discount", 3.0] }, 0.004999999888241291] } } }
""");
    }

    public override async Task Where_mathf_square(bool async)
    {
#if EF8 || EF9
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: MathF mapping issue EF-237
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.Where_mathf_square(async));
            return;
        }
#endif

        await base.Where_mathf_square(async);

        AssertMql(
"""
OrderDetails.{ "$match" : { "$expr" : { "$gt" : [{ "$pow" : ["$Discount", 2.0] }, 0.05000000074505806] } } }
""");
    }

    public override async Task Where_mathf_round2(bool async)
    {
        // Fails: MathF mapping issue EF-237
        await AssertTranslationFailed(() =>
            base.Where_mathf_round2(async));

        AssertMqlLoggedByFallback(
            """
            OrderDetails.
            """);
    }

    public override async Task Select_mathf_round(bool async)
    {
#if EF8 || EF9
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: MathF mapping issue EF-237
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.Select_mathf_round(async));
            return;
        }
#endif

        await base.Select_mathf_round(async);

        AssertMql(
            """
            Orders.{ "$match" : { "_id" : { "$lt" : 10250 } } }, { "$project" : { "_v" : { "$round" : "$_id" }, "_id" : 0 } }
            """);
    }

    public override async Task Select_mathf_round2(bool async)
    {
        // Fails: MathF mapping issue EF-237
        await AssertTranslationFailed(() =>
            base.Select_mathf_round2(async));

        AssertMqlLoggedByFallback(
            """
            OrderDetails.
            """);
    }

    public override async Task Where_mathf_truncate(bool async)
    {
        // Fails: MathF mapping issue EF-237
        await AssertTranslationFailed(() =>
            base.Where_mathf_truncate(async));

        AssertMqlLoggedByFallback(
            """
            OrderDetails.
            """);
    }

    public override async Task Select_mathf_truncate(bool async)
    {
        // Fails: MathF mapping issue EF-237
        await AssertTranslationFailed(() =>
            base.Select_mathf_truncate(async));

        AssertMqlLoggedByFallback(
            """
            OrderDetails.
            """);
    }

    public override async Task Where_mathf_exp(bool async)
    {
#if EF8 || EF9
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: MathF mapping issue EF-237
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.Where_mathf_exp(async));
            return;
        }
#endif

        await base.Where_mathf_exp(async);

        AssertMql(
"""
OrderDetails.{ "$match" : { "$and" : [{ "_id.OrderID" : { "$eq" : 11077 } }, { "$expr" : { "$gt" : [{ "$exp" : "$Discount" }, 1.0] } }] } }
""");
    }

    public override async Task Where_mathf_log10(bool async)
    {
#if EF8 || EF9
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: MathF mapping issue EF-237
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.Where_mathf_log10(async));
            return;
        }
#endif

        await base.Where_mathf_log10(async);

        AssertMql(
"""
OrderDetails.{ "$match" : { "$and" : [{ "_id.OrderID" : { "$eq" : 11077 }, "Discount" : { "$gt" : 0.0 } }, { "$expr" : { "$lt" : [{ "$log10" : "$Discount" }, 0.0] } }] } }
""");
    }

    public override async Task Where_mathf_log(bool async)
    {
#if EF8 || EF9
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: MathF mapping issue EF-237
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.Where_mathf_log(async));
            return;
        }
#endif

        await base.Where_mathf_log(async);

        AssertMql(
"""
OrderDetails.{ "$match" : { "$and" : [{ "_id.OrderID" : { "$eq" : 11077 }, "Discount" : { "$gt" : 0.0 } }, { "$expr" : { "$lt" : [{ "$ln" : "$Discount" }, 0.0] } }] } }
""");
    }

    public override async Task Where_mathf_log_new_base(bool async)
    {
#if EF8 || EF9
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: MathF mapping issue EF-237
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.Where_mathf_log_new_base(async));
            return;
        }
#endif

        await base.Where_mathf_log_new_base(async);

#if EF9
        AssertMql(
            """
            OrderDetails.{ "$match" : { "$and" : [{ "_id.OrderID" : { "$eq" : 11077 }, "Discount" : { "$gt" : 0.0 } }, { "$expr" : { "$lt" : [{ "$log" : ["$Discount", 7.0] }, -1.0] } }] } }
            """);
#else
        AssertMql(
            """
            OrderDetails.{ "$match" : { "$and" : [{ "_id.OrderID" : { "$eq" : 11077 }, "Discount" : { "$gt" : 0.0 } }, { "$expr" : { "$lt" : [{ "$log" : ["$Discount", 7.0] }, 0.0] } }] } }
            """);
#endif
    }

    public override async Task Where_mathf_sqrt(bool async)
    {
#if EF8 || EF9
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: MathF mapping issue EF-237
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.Where_mathf_sqrt(async));
            return;
        }
#endif

        await base.Where_mathf_sqrt(async);

        AssertMql(
"""
OrderDetails.{ "$match" : { "$and" : [{ "_id.OrderID" : { "$eq" : 11077 } }, { "$expr" : { "$gt" : [{ "$sqrt" : "$Discount" }, 0.0] } }] } }
""");
    }

    public override async Task Where_mathf_acos(bool async)
    {
#if EF8 || EF9
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: MathF mapping issue EF-237
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.Where_mathf_acos(async));
            return;
        }
#endif

        await base.Where_mathf_acos(async);

        AssertMql(
"""
OrderDetails.{ "$match" : { "$and" : [{ "_id.OrderID" : { "$eq" : 11077 } }, { "$expr" : { "$gt" : [{ "$acos" : "$Discount" }, 1.0] } }] } }
""");
    }

    public override async Task Where_mathf_asin(bool async)
    {
#if EF8 || EF9
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: MathF mapping issue EF-237
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.Where_mathf_asin(async));
            return;
        }
#endif

        await base.Where_mathf_asin(async);

        AssertMql(
"""
OrderDetails.{ "$match" : { "$and" : [{ "_id.OrderID" : { "$eq" : 11077 } }, { "$expr" : { "$gt" : [{ "$asin" : "$Discount" }, 0.0] } }] } }
""");
    }

    public override async Task Where_mathf_atan(bool async)
    {
#if EF8 || EF9
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: MathF mapping issue EF-237
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.Where_mathf_atan(async));
            return;
        }
#endif

        await base.Where_mathf_atan(async);

        AssertMql(
"""
OrderDetails.{ "$match" : { "$and" : [{ "_id.OrderID" : { "$eq" : 11077 } }, { "$expr" : { "$gt" : [{ "$atan" : "$Discount" }, 0.0] } }] } }
""");
    }

    public override async Task Where_mathf_atan2(bool async)
    {
#if EF8 || EF9
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: MathF mapping issue EF-237
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.Where_mathf_atan2(async));
            return;
        }
#endif

        await base.Where_mathf_atan2(async);

        AssertMql(
"""
OrderDetails.{ "$match" : { "$and" : [{ "_id.OrderID" : { "$eq" : 11077 } }, { "$expr" : { "$gt" : [{ "$atan2" : ["$Discount", 1.0] }, 0.0] } }] } }
""");
    }

    public override async Task Where_mathf_cos(bool async)
    {
#if EF8 || EF9
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: MathF mapping issue EF-237
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.Where_mathf_cos(async));
            return;
        }
#endif

        await base.Where_mathf_cos(async);

        AssertMql(
"""
OrderDetails.{ "$match" : { "$and" : [{ "_id.OrderID" : { "$eq" : 11077 } }, { "$expr" : { "$gt" : [{ "$cos" : "$Discount" }, 0.0] } }] } }
""");
    }

    public override async Task Where_mathf_sin(bool async)
    {
#if EF8 || EF9
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: MathF mapping issue EF-237
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.Where_mathf_sin(async));
            return;
        }
#endif

        await base.Where_mathf_sin(async);

        AssertMql(
"""
OrderDetails.{ "$match" : { "$and" : [{ "_id.OrderID" : { "$eq" : 11077 } }, { "$expr" : { "$gt" : [{ "$sin" : "$Discount" }, 0.0] } }] } }
""");
    }

    public override async Task Where_mathf_tan(bool async)
    {
#if EF8 || EF9
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: MathF mapping issue EF-237
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.Where_mathf_tan(async));
            return;
        }
#endif

        await base.Where_mathf_tan(async);

        AssertMql(
"""
OrderDetails.{ "$match" : { "$and" : [{ "_id.OrderID" : { "$eq" : 11077 } }, { "$expr" : { "$gt" : [{ "$tan" : "$Discount" }, 0.0] } }] } }
""");
    }

    public override async Task Where_mathf_sign(bool async)
    {
#if EF8 || EF9
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: MathF mapping issue EF-237
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.Where_mathf_sign(async));
            return;
        }
#endif

        await base.Where_mathf_sign(async);

        AssertMql(
"""
OrderDetails.{ "$match" : { "$and" : [{ "_id.OrderID" : { "$eq" : 11077 } }, { "$expr" : { "$gt" : [{ "$switch" : { "branches" : [{ "case" : { "$gt" : ["$Discount", 0] }, "then" : 1 }, { "case" : { "$lt" : ["$Discount", 0] }, "then" : -1 }], "default" : 0 } }, 0] } }] } }
""");
    }

    public override async Task Where_mathf_degrees(bool async)
    {
#if EF8 || EF9
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: MathF mapping issue EF-237
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.Where_mathf_degrees(async));
            return;
        }
#endif

        await base.Where_mathf_degrees(async);

        AssertMql(
"""
OrderDetails.{ "$match" : { "$and" : [{ "_id.OrderID" : { "$eq" : 11077 } }, { "$expr" : { "$gt" : [{ "$radiansToDegrees" : "$Discount" }, 0.0] } }] } }
""");
    }

    public override async Task Where_mathf_radians(bool async)
    {
#if EF8 || EF9
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: MathF mapping issue EF-237
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.Where_mathf_radians(async));
            return;
        }
#endif

        await base.Where_mathf_radians(async);

        AssertMql(
"""
OrderDetails.{ "$match" : { "$and" : [{ "_id.OrderID" : { "$eq" : 11077 } }, { "$expr" : { "$gt" : [{ "$degreesToRadians" : "$Discount" }, 0.0] } }] } }
""");
    }

    public override async Task Where_guid_newguid(bool async)
    {
#if EF8 || EF9
        // EF-255: Guid.NewGuid has no per-row server-side equivalent; the provider throws instead of baking one value.
        await Assert.ThrowsAsync<InvalidOperationException>(() => base.Where_guid_newguid(async));
#else
        await base.Where_guid_newguid(async);

        AssertMql(
            """
            Customers.
            """);
#endif
    }

    public override async Task Where_string_to_upper(bool async)
    {
        await base.Where_string_to_upper(async);

        AssertMql(
            """
Customers.{ "$match" : { "_id" : { "$regularExpression" : { "pattern" : "^ALFKI$", "options" : "is" } } } }
""");
    }

    public override async Task Where_string_to_lower(bool async)
    {
        await base.Where_string_to_lower(async);

        AssertMql(
            """
Customers.{ "$match" : { "_id" : { "$regularExpression" : { "pattern" : "^alfki$", "options" : "is" } } } }
""");
    }

    public override async Task Where_functions_nested(bool async)
    {
        await base.Where_functions_nested(async);

        AssertMql(
            """
Customers.{ "$match" : { "$expr" : { "$eq" : [{ "$pow" : [{ "$strLenCP" : "$_id" }, 2.0] }, 25.0] } } }
""");
    }

    public override async Task Convert_ToBoolean(bool async)
    {
        // Fails: Translate Convert methods issue EF-235
        await AssertTranslationFailed(() =>
            base.Convert_ToBoolean(async));

        AssertMqlLoggedByFallback(
            """
            Orders.
            """);
    }

    public override async Task Convert_ToByte(bool async)
    {
        // Fails: Translate Convert methods issue EF-235
        await AssertTranslationFailed(() =>
            base.Convert_ToByte(async));

        AssertMqlLoggedByFallback(
            """
            Orders.
            """);
    }

    public override async Task Convert_ToDecimal(bool async)
    {
        // Fails: Translate Convert methods issue EF-235
        await AssertTranslationFailed(() =>
            base.Convert_ToDecimal(async));

        AssertMqlLoggedByFallback(
            """
            Orders.
            """);
    }

    public override async Task Convert_ToDouble(bool async)
    {
        // Fails: Translate Convert methods issue EF-235
        await AssertTranslationFailed(() =>
            base.Convert_ToDouble(async));

        AssertMqlLoggedByFallback(
            """
            Orders.
            """);
    }

    public override async Task Convert_ToInt16(bool async)
    {
        // Fails: Translate Convert methods issue EF-235
        await AssertTranslationFailed(() =>
            base.Convert_ToInt16(async));

        AssertMqlLoggedByFallback(
            """
            Orders.
            """);
    }

    public override async Task Convert_ToInt32(bool async)
    {
        // Fails: Translate Convert methods issue EF-235
        await AssertTranslationFailed(() =>
            base.Convert_ToInt32(async));

        AssertMqlLoggedByFallback(
            """
            Orders.
            """);
    }

    public override async Task Convert_ToInt64(bool async)
    {
        // Fails: Translate Convert methods issue EF-235
        await AssertTranslationFailed(() =>
            base.Convert_ToInt64(async));

        AssertMqlLoggedByFallback(
            """
            Orders.
            """);
    }

    public override async Task Convert_ToString(bool async)
    {
        // Fails: Translate Convert methods issue EF-235
        await AssertTranslationFailed(() =>
            base.Convert_ToString(async));

        AssertMqlLoggedByFallback(
            """
            Orders.
            """);
    }

    public override async Task Indexof_with_emptystring(bool async)
    {
        await base.Indexof_with_emptystring(async);

#if EF9
        AssertMql(
            """
Customers.{ "$match" : { "Region" : { "$regularExpression" : { "pattern" : "$", "options" : "s" } } } }
""");
#else
        AssertMql(
            """
Customers.{ "$match" : { "ContactName" : { "$regularExpression" : { "pattern" : "$", "options" : "s" } } } }
""");
#endif
    }

    public override async Task Indexof_with_one_constant_arg(bool async)
    {
        await base.Indexof_with_one_constant_arg(async);

        AssertMql(
            """
Customers.{ "$match" : { "ContactName" : { "$regularExpression" : { "pattern" : "^.{1}a", "options" : "s" } } } }
""");
    }

    public override async Task Indexof_with_one_parameter_arg(bool async)
    {
        await base.Indexof_with_one_parameter_arg(async);

        AssertMql(
            """
Customers.{ "$match" : { "ContactName" : { "$regularExpression" : { "pattern" : "^.{1}a", "options" : "s" } } } }
""");
    }

    public override async Task Indexof_with_constant_starting_position(bool async)
    {
        await base.Indexof_with_constant_starting_position(async);

        AssertMql(
            """
Customers.{ "$match" : { "ContactName" : { "$regularExpression" : { "pattern" : "^.{2}(?!.{0,1}a).{2}a", "options" : "s" } } } }
""");
    }

    public override async Task Indexof_with_parameter_starting_position(bool async)
    {
        await base.Indexof_with_parameter_starting_position(async);

        AssertMql(
            """
Customers.{ "$match" : { "ContactName" : { "$regularExpression" : { "pattern" : "^.{2}(?!.{0,1}a).{2}a", "options" : "s" } } } }
""");
    }

    public override async Task Replace_with_emptystring(bool async)
    {
        await base.Replace_with_emptystring(async);

        AssertMql(
            """
Customers.{ "$match" : { "$expr" : { "$eq" : [{ "$replaceAll" : { "input" : "$ContactName", "find" : "ia", "replacement" : "" } }, "Mar Anders"] } } }
""");
    }

    public override async Task Replace_using_property_arguments(bool async)
    {
        await base.Replace_using_property_arguments(async);

        AssertMql(
            """
Customers.{ "$match" : { "$expr" : { "$eq" : [{ "$replaceAll" : { "input" : "$ContactName", "find" : "$ContactName", "replacement" : "$_id" } }, "$_id"] } } }
""");
    }

    public override async Task Substring_with_one_arg_with_zero_startindex(bool async)
    {
        await base.Substring_with_one_arg_with_zero_startindex(async);

        AssertMql(
            """
Customers.{ "$match" : { "$expr" : { "$eq" : [{ "$substrCP" : ["$_id", 0, { "$strLenCP" : "$_id" }] }, "ALFKI"] } } }, { "$project" : { "_v" : "$ContactName", "_id" : 0 } }
""");
    }

    public override async Task Substring_with_one_arg_with_constant(bool async)
    {
        await base.Substring_with_one_arg_with_constant(async);

        AssertMql(
            """
Customers.{ "$match" : { "$expr" : { "$eq" : [{ "$substrCP" : ["$_id", 1, { "$subtract" : [{ "$strLenCP" : "$_id" }, 1] }] }, "LFKI"] } } }, { "$project" : { "_v" : "$ContactName", "_id" : 0 } }
""");
    }

    public override async Task Substring_with_one_arg_with_closure(bool async)
    {
        await base.Substring_with_one_arg_with_closure(async);

        AssertMql(
            """
Customers.{ "$match" : { "$expr" : { "$eq" : [{ "$substrCP" : ["$_id", 2, { "$subtract" : [{ "$strLenCP" : "$_id" }, 2] }] }, "FKI"] } } }, { "$project" : { "_v" : "$ContactName", "_id" : 0 } }
""");
    }

    public override async Task Substring_with_two_args_with_zero_startindex(bool async)
    {
        await base.Substring_with_two_args_with_zero_startindex(async);

        AssertMql(
            """
Customers.{ "$match" : { "_id" : "ALFKI" } }, { "$project" : { "_v" : { "$cond" : { "if" : { "$in" : [{ "$type" : "$ContactName" }, ["null", "missing"]] }, "then" : null, "else" : { "$substrCP" : ["$ContactName", 0, 3] } } }, "_id" : 0 } }
""");
    }

    public override async Task Substring_with_two_args_with_zero_length(bool async)
    {
        await base.Substring_with_two_args_with_zero_length(async);

        AssertMql(
            """
Customers.{ "$match" : { "_id" : "ALFKI" } }, { "$project" : { "_v" : { "$cond" : { "if" : { "$in" : [{ "$type" : "$ContactName" }, ["null", "missing"]] }, "then" : null, "else" : { "$substrCP" : ["$ContactName", 2, 0] } } }, "_id" : 0 } }
""");
    }

    public override async Task Substring_with_two_args_with_constant(bool async)
    {
        await base.Substring_with_two_args_with_constant(async);

        AssertMql(
            """
Customers.{ "$match" : { "_id" : "ALFKI" } }, { "$project" : { "_v" : { "$cond" : { "if" : { "$in" : [{ "$type" : "$ContactName" }, ["null", "missing"]] }, "then" : null, "else" : { "$substrCP" : ["$ContactName", 1, 3] } } }, "_id" : 0 } }
""");
    }

    public override async Task Substring_with_two_args_with_closure(bool async)
    {
        await base.Substring_with_two_args_with_closure(async);

        AssertMql(
            """
Customers.{ "$match" : { "_id" : "ALFKI" } }, { "$project" : { "_v" : { "$cond" : { "if" : { "$in" : [{ "$type" : "$ContactName" }, ["null", "missing"]] }, "then" : null, "else" : { "$substrCP" : ["$ContactName", 2, 3] } } }, "_id" : 0 } }
""");
    }

    public override async Task Substring_with_two_args_with_Index_of(bool async)
    {
        await base.Substring_with_two_args_with_Index_of(async);

        AssertMql(
            """
Customers.{ "$match" : { "_id" : "ALFKI" } }, { "$project" : { "_v" : { "$cond" : { "if" : { "$in" : [{ "$type" : "$ContactName" }, ["null", "missing"]] }, "then" : null, "else" : { "$substrCP" : ["$ContactName", { "$indexOfCP" : ["$ContactName", "a"] }, 3] } } }, "_id" : 0 } }
""");
    }

    public override async Task IsNullOrEmpty_in_predicate(bool async)
    {
        await base.IsNullOrEmpty_in_predicate(async);

        AssertMql(
            """
Customers.{ "$match" : { "Region" : { "$in" : [null, ""] } } }
""");
    }

    public override async Task IsNullOrEmpty_in_projection(bool async)
    {
        await base.IsNullOrEmpty_in_projection(async);

        AssertMql(
            """
Customers.{ "$project" : { "_id" : "$_id", "Value" : { "$in" : ["$Region", [null, ""]] } } }
""");
    }

    public override async Task IsNullOrEmpty_negated_in_predicate(bool async)
    {
        await base.IsNullOrEmpty_negated_in_predicate(async);

        AssertMql(
            """
Customers.{ "$match" : { "Region" : { "$nin" : [null, ""] } } }
""");
    }

    public override async Task IsNullOrEmpty_negated_in_projection(bool async)
    {
        await base.IsNullOrEmpty_negated_in_projection(async);

        AssertMql(
            """
Customers.{ "$project" : { "_id" : "$_id", "Value" : { "$not" : { "$in" : ["$Region", [null, ""]] } } } }
""");
    }

    public override async Task IsNullOrWhiteSpace_in_predicate(bool async)
    {
        await base.IsNullOrWhiteSpace_in_predicate(async);

        AssertMql(
            """
Customers.{ "$match" : { "Region" : { "$in" : [null, { "$regularExpression" : { "pattern" : "^\\s*$", "options" : "" } }] } } }
""");
    }

    public override async Task IsNullOrWhiteSpace_in_predicate_on_non_nullable_column(bool async)
    {
        await base.IsNullOrWhiteSpace_in_predicate_on_non_nullable_column(async);

        AssertMql(
            """
Customers.{ "$match" : { "_id" : { "$in" : [null, { "$regularExpression" : { "pattern" : "^\\s*$", "options" : "" } }] } } }
""");
    }

    public override async Task TrimStart_without_arguments_in_predicate(bool async)
    {
#if EF8 || EF9
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: Translate string.Trim methods issue EF-241
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.TrimStart_without_arguments_in_predicate(async));
            return;
        }
#endif

        await base.TrimStart_without_arguments_in_predicate(async);

        AssertMql(
            """
            Customers.{ "$match" : { "$expr" : { "$eq" : [{ "$ltrim" : { "input" : "$ContactTitle", "chars" : "\t\n\u000b\f\r \u0085             \u2028\u2029  　" } }, { "$literal" : "Owner" }] } } }
            """);
    }

    public override async Task TrimStart_with_char_argument_in_predicate(bool async)
    {
#if EF8 || EF9
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: Translate string.Trim methods issue EF-241
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.TrimStart_with_char_argument_in_predicate(async));
            return;
        }
#endif

        await base.TrimStart_with_char_argument_in_predicate(async);

        AssertMql(
            """
            Customers.{ "$match" : { "$expr" : { "$eq" : [{ "$ltrim" : { "input" : "$ContactTitle", "chars" : { "$literal" : "O" } } }, { "$literal" : "wner" }] } } }
            """);
    }

    public override async Task TrimStart_with_char_array_argument_in_predicate(bool async)
    {
        await base.TrimStart_with_char_array_argument_in_predicate(async);

        AssertMql(
            """
Customers.{ "$match" : { "ContactTitle" : { "$regularExpression" : { "pattern" : "^[Ow]*(?![Ow])ner$", "options" : "s" } } } }
""");
    }

    public override async Task TrimEnd_without_arguments_in_predicate(bool async)
    {
#if EF8 || EF9
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: Translate string.Trim methods issue EF-241
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.TrimEnd_without_arguments_in_predicate(async));
            return;
        }
#endif

        await base.TrimEnd_without_arguments_in_predicate(async);

        AssertMql(
            """
            Customers.{ "$match" : { "$expr" : { "$eq" : [{ "$rtrim" : { "input" : "$ContactTitle", "chars" : "\t\n\u000b\f\r \u0085             \u2028\u2029  　" } }, { "$literal" : "Owner" }] } } }
            """);
    }

    public override async Task TrimEnd_with_char_argument_in_predicate(bool async)
    {
#if EF8 || EF9
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: Translate string.Trim methods issue EF-241
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.TrimEnd_with_char_argument_in_predicate(async));
            return;
        }
#endif

        await base.TrimEnd_with_char_argument_in_predicate(async);

        AssertMql(
            """
            Customers.{ "$match" : { "$expr" : { "$eq" : [{ "$rtrim" : { "input" : "$ContactTitle", "chars" : { "$literal" : "r" } } }, { "$literal" : "Owne" }] } } }
            """);
    }

    public override async Task TrimEnd_with_char_array_argument_in_predicate(bool async)
    {
        await base.TrimEnd_with_char_array_argument_in_predicate(async);

        AssertMql(
            """
Customers.{ "$match" : { "ContactTitle" : { "$regularExpression" : { "pattern" : "^Own(?<![er])[er]*$", "options" : "s" } } } }
""");
    }

    public override async Task Trim_without_argument_in_predicate(bool async)
    {
        await base.Trim_without_argument_in_predicate(async);

        AssertMql(
            """
Customers.{ "$match" : { "ContactTitle" : { "$regularExpression" : { "pattern" : "^(?:\\s*(?!\\s)|(?=\\s*$))Owner(?<!\\s)\\s*$", "options" : "s" } } } }
""");
    }

    public override async Task Trim_with_char_argument_in_predicate(bool async)
    {
#if EF8 || EF9
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: Translate string.Trim methods issue EF-241
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.Trim_with_char_argument_in_predicate(async));
            return;
        }
#endif

        await base.Trim_with_char_argument_in_predicate(async);

        AssertMql(
            """
            Customers.{ "$match" : { "$expr" : { "$eq" : [{ "$trim" : { "input" : "$ContactTitle", "chars" : { "$literal" : "O" } } }, { "$literal" : "wner" }] } } }
            """);
    }

    public override async Task Trim_with_char_array_argument_in_predicate(bool async)
    {
        await base.Trim_with_char_array_argument_in_predicate(async);

        AssertMql(
            """
Customers.{ "$match" : { "ContactTitle" : { "$regularExpression" : { "pattern" : "^(?:[Or]*(?![Or])|(?=[Or]*$))wne(?<![Or])[Or]*$", "options" : "s" } } } }
""");
    }

    public override async Task Order_by_length_twice(bool async)
    {
        await base.Order_by_length_twice(async);

#if EF8 || EF9
        AssertMql(
            """
Customers.{ "$project" : { "_id" : 0, "_document" : "$$ROOT", "_key1" : { "$strLenCP" : "$_id" }, "_key2" : { "$strLenCP" : "$_id" } } }, { "$sort" : { "_key1" : 1, "_key2" : 1, "_document._id" : 1 } }, { "$replaceRoot" : { "newRoot" : "$_document" } }
""");
#else
        AssertMql(
            """
            Customers.{ "$project" : { "_id" : 0, "_document" : "$$ROOT", "_key1" : { "$strLenCP" : "$_id" }, "_key2" : { "$strLenCP" : "$_id" } } }, { "$sort" : { "_key1" : 1, "_key2" : 1, "_document._id" : 1 } }, { "$replaceRoot" : { "newRoot" : "$_document" } }
            """);
#endif
    }

    public override async Task Order_by_length_twice_followed_by_projection_of_naked_collection_navigation(bool async)
    {
        // Fails: Cross-document navigation access issue EF-216
        await AssertTranslationFailed(() =>
            base.Order_by_length_twice_followed_by_projection_of_naked_collection_navigation(async));

        AssertMql(
        );
    }

    public override async Task Static_string_equals_in_predicate(bool async)
    {
        await base.Static_string_equals_in_predicate(async);

        AssertMql(
            """
Customers.{ "$match" : { "_id" : "ANATR" } }
""");
    }

    public override async Task Static_equals_nullable_datetime_compared_to_non_nullable(bool async)
    {
        // Fails: MongoDB DateTimeKind handling EF-X006
        var arg = new DateTime(1996, 7, 4, 0, 0, 0, DateTimeKind.Utc);

        await AssertQuery(
            async,
            ss => ss.Set<Order>().Where(o => Equals(o.OrderDate, arg)));

        AssertMql(
            """
Orders.{ "$match" : { "OrderDate" : { "$date" : "1996-07-04T00:00:00Z" } } }
""");
    }

    public override async Task Static_equals_int_compared_to_long(bool async)
    {
        await base.Static_equals_int_compared_to_long(async);

        AssertMql(
            """
            Orders.{ "$match" : { "_id" : { "$type" : -1 } } }
            """);
    }

    public override async Task Where_DateOnly_FromDateTime(bool async)
    {
        // Fails: DateOnly support issue EF-242
        await AssertTranslationFailed(() =>
            base.Where_DateOnly_FromDateTime(async));

        AssertMqlLoggedByFallback(
            """
            Orders.
            """);
    }

    public override async Task Projecting_Math_Truncate_and_ordering_by_it_twice(bool async)
    {
        await base.Projecting_Math_Truncate_and_ordering_by_it_twice(async);

        AssertMql(
            """
Orders.{ "$match" : { "_id" : { "$lt" : 10250 } } }, { "$project" : { "_id" : 0, "_document" : "$$ROOT", "_key1" : { "$trunc" : "$_id" } } }, { "$sort" : { "_key1" : 1 } }, { "$replaceRoot" : { "newRoot" : "$_document" } }, { "$project" : { "_id" : 0, "_document" : "$$ROOT", "_key1" : { "$trunc" : "$_id" } } }, { "$sort" : { "_key1" : 1 } }, { "$replaceRoot" : { "newRoot" : "$_document" } }, { "$project" : { "A" : { "$trunc" : "$_id" }, "_id" : 0 } }
""");
    }

    public override async Task Projecting_Math_Truncate_and_ordering_by_it_twice2(bool async)
    {
        await base.Projecting_Math_Truncate_and_ordering_by_it_twice2(async);

        AssertMql(
            """
Orders.{ "$match" : { "_id" : { "$lt" : 10250 } } }, { "$project" : { "_id" : 0, "_document" : "$$ROOT", "_key1" : { "$trunc" : "$_id" } } }, { "$sort" : { "_key1" : 1 } }, { "$replaceRoot" : { "newRoot" : "$_document" } }, { "$project" : { "_id" : 0, "_document" : "$$ROOT", "_key1" : { "$trunc" : "$_id" } } }, { "$sort" : { "_key1" : -1 } }, { "$replaceRoot" : { "newRoot" : "$_document" } }, { "$project" : { "A" : { "$trunc" : "$_id" }, "_id" : 0 } }
""");
    }

    public override async Task Projecting_Math_Truncate_and_ordering_by_it_twice3(bool async)
    {
        await base.Projecting_Math_Truncate_and_ordering_by_it_twice3(async);

        AssertMql(
            """
Orders.{ "$match" : { "_id" : { "$lt" : 10250 } } }, { "$project" : { "_id" : 0, "_document" : "$$ROOT", "_key1" : { "$trunc" : "$_id" }, "_key2" : { "$trunc" : "$_id" } } }, { "$sort" : { "_key1" : -1, "_key2" : 1 } }, { "$replaceRoot" : { "newRoot" : "$_document" } }, { "$project" : { "A" : { "$trunc" : "$_id" }, "_id" : 0 } }
""");
    }

    public override async Task Regex_IsMatch_MethodCall(bool async)
    {
        await base.Regex_IsMatch_MethodCall(async);

        AssertMql(
            """
            Customers.{ "$match" : { "_id" : { "$regularExpression" : { "pattern" : "^T", "options" : "" } } } }
            """);
    }

    public override async Task Regex_IsMatch_MethodCall_constant_input(bool async)
    {
#if EF8 || EF9
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: Regex with non-constant pattern issue EF-247
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.Regex_IsMatch_MethodCall_constant_input(async));
            return;
        }
#endif

        await base.Regex_IsMatch_MethodCall_constant_input(async);

        AssertMql(
            """
            Customers.{ "$match" : { "$expr" : { "$regexMatch" : { "input" : { "$literal" : "ALFKI" }, "regex" : "$_id", "options" : "" } } } }
            """);
    }

    public override async Task Datetime_subtraction_TotalDays(bool async)
    {
        // Fails: DateTime subtraction issue EF-246
        await AssertTranslationFailed(() =>
            base.Datetime_subtraction_TotalDays(async));

        AssertMqlLoggedByFallback(
            """
            Orders.
            """);
    }

#if EF9
    public override async Task Select_ToString_IndexOf(bool async)
    {
        await base.Select_ToString_IndexOf(async);

        AssertMql(
            """
Orders.{ "$match" : { "$expr" : { "$eq" : [{ "$indexOfCP" : [{ "$toString" : "$_id" }, "123"] }, -1] } } }
""");
    }

    public override async Task Select_IndexOf_ToString(bool async)
    {
        await base.Select_IndexOf_ToString(async);

        AssertMql(
            """
Orders.{ "$match" : { "$expr" : { "$eq" : [{ "$indexOfCP" : ["123", { "$toString" : "$_id" }] }, -1] } } }
""");
    }

    public override async Task String_Contains_in_projection(bool async)
    {
        await base.String_Contains_in_projection(async);

        AssertMql(
            """
Customers.{ "$project" : { "_id" : "$_id", "Value" : { "$gte" : [{ "$indexOfCP" : ["$CompanyName", "$ContactName"] }, 0] } } }
""");
    }

    public override async Task String_Contains_negated_in_predicate(bool async)
    {
        await base.String_Contains_negated_in_predicate(async);

        AssertMql(
            """
Customers.{ "$match" : { "$nor" : [{ "$expr" : { "$gte" : [{ "$indexOfCP" : ["$CompanyName", "$ContactName"] }, 0] } }] } }
""");
    }

    public override async Task String_Contains_negated_in_projection(bool async)
    {
        await base.String_Contains_negated_in_projection(async);

        AssertMql(
            """
Customers.{ "$project" : { "_id" : "$_id", "Value" : { "$not" : { "$gte" : [{ "$indexOfCP" : ["$CompanyName", "$ContactName"] }, 0] } } } }
""");
    }

    public override async Task String_Contains_with_StringComparison_Ordinal(bool async)
    {
#if EF9
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: StartsWith/Contains/EndsWith Ordinal/OrdinalIgnoreCase issue EF-243
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.String_Contains_with_StringComparison_Ordinal(async));
            return;
        }
#endif

        await base.String_Contains_with_StringComparison_Ordinal(async);

        AssertMql(
            """
Customers.{ "$match" : { "ContactName" : { "$regularExpression" : { "pattern" : "M", "options" : "s" } } } }
""");
    }

    public override async Task String_Contains_with_StringComparison_OrdinalIgnoreCase(bool async)
    {
#if EF9
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: StartsWith/Contains/EndsWith Ordinal/OrdinalIgnoreCase issue EF-243
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.String_Contains_with_StringComparison_OrdinalIgnoreCase(async));
            return;
        }
#endif

        await base.String_Contains_with_StringComparison_OrdinalIgnoreCase(async);

        AssertMql(
            """
Customers.{ "$match" : { "ContactName" : { "$regularExpression" : { "pattern" : "M", "options" : "is" } } } }
""");
    }

    public override async Task String_Contains_with_StringComparison_unsupported(bool async)
    {
        // These are translated by the Mongo provider.
        await AssertQuery(async, ss => ss.Set<Customer>().Where(c => c.ContactName.Contains("M", StringComparison.CurrentCulture)));
        await AssertQuery(async, ss => ss.Set<Customer>().Where(c => c.ContactName.Contains("m", StringComparison.CurrentCultureIgnoreCase)));

        // Fails: StartsWith/Contains/EndsWith Ordinal/OrdinalIgnoreCase issue EF-243
        await AssertTranslationFailed(() =>
            AssertQuery(async, ss => ss.Set<Customer>().Where(c => c.ContactName.Contains("M", StringComparison.InvariantCulture))));

        // Fails: StartsWith/Contains/EndsWith Ordinal/OrdinalIgnoreCase issue EF-243
        await AssertTranslationFailed(() =>
            AssertQuery(async, ss => ss.Set<Customer>().Where(c => c.ContactName.Contains("M", StringComparison.InvariantCultureIgnoreCase))));

        // The two Invariant refusals log MQL only when driver-LINQ attempts them (not under NativeOnly).
        if (MongoSpecTestHelpers.IsNativeOnly)
        {
            AssertMql(
                """
Customers.{ "$match" : { "ContactName" : { "$regularExpression" : { "pattern" : "M", "options" : "s" } } } }
""",
                //
                """
Customers.{ "$match" : { "ContactName" : { "$regularExpression" : { "pattern" : "m", "options" : "is" } } } }
""");
            return;
        }

        AssertMql(
            """
Customers.{ "$match" : { "ContactName" : { "$regularExpression" : { "pattern" : "M", "options" : "s" } } } }
""",
            //
            """
Customers.{ "$match" : { "ContactName" : { "$regularExpression" : { "pattern" : "m", "options" : "is" } } } }
""",
            //
            """
Customers.
""",
            //
            """
Customers.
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

    // Accepts any translation-failure exception (NativeTranslationNotSupportedException under NativeOnly, or the
    // EF/driver exceptions the driver-LINQ fallback throws), but not assertion failures, so wrong-data
    // regressions still fail.
    protected new static Task AssertTranslationFailed(Func<Task> query)
        => MongoSpecTestHelpers.AssertNativeTranslationFailedAsync(query);
}

#endif
