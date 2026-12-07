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

#if !EF8 && !EF9

using System;
using System.Linq;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query.Translations;
using Microsoft.EntityFrameworkCore.TestModels.BasicTypesModel;
using Microsoft.EntityFrameworkCore.TestUtilities;
using MongoDB.Driver;
using MongoDB.EntityFrameworkCore.FunctionalTests.Utilities;
using MongoDB.EntityFrameworkCore.SpecificationTests.Query;
using Xunit;
#if !EF11
using Xunit.Abstractions;
#endif

namespace MongoDB.EntityFrameworkCore.SpecificationTests.Query.Translations;

public class MathTranslationsMongoTest : MathTranslationsTestBase<MongoBasicTypesQueryFixture>
{
    public MathTranslationsMongoTest(MongoBasicTypesQueryFixture fixture, ITestOutputHelper testOutputHelper)
        : base(fixture)
    {
        Fixture.TestMqlLoggerFactory.Clear();
    }

    [ConditionalFact]
    public virtual void Check_all_tests_overridden()
        => TestHelpers.AssertAllMethodsOverridden(GetType());

    public override async Task Abs_decimal()
    {
        await base.Abs_decimal();

        AssertMql(
            """
            BasicTypesEntities.{ "$match" : { "$expr" : { "$eq" : [{ "$abs" : "$Decimal" }, { "$numberDecimal" : "9.5" }] } } }
            """);
    }

    public override async Task Abs_int()
    {
        await base.Abs_int();

        AssertMql(
            """
            BasicTypesEntities.{ "$match" : { "$expr" : { "$eq" : [{ "$abs" : "$Int" }, 9] } } }
            """);
    }

    public override async Task Abs_double()
    {
        await base.Abs_double();

        AssertMql(
            """
            BasicTypesEntities.{ "$match" : { "$expr" : { "$eq" : [{ "$abs" : "$Double" }, 9.5] } } }
            """);
    }

    public override async Task Abs_float()
    {
        await base.Abs_float();

        AssertMql(
            """
            BasicTypesEntities.{ "$match" : { "$expr" : { "$eq" : [{ "$toDouble" : { "$abs" : "$Float" } }, 9.5] } } }
            """);
    }
    public override async Task Ceiling()
    {
        await base.Ceiling();

        AssertMql(
            """
            BasicTypesEntities.{ "$match" : { "$expr" : { "$eq" : [{ "$ceil" : "$Double" }, 9.0] } } }
            """);
    }

    public override async Task Ceiling_float()
    {
#if EF10 || EF11
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: the driver's LINQ provider cannot run this query (Expression not supported: Ceiling(b.Float))
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.Ceiling_float());
            return;
        }
#endif

        await base.Ceiling_float();

        AssertMql(
            """
            BasicTypesEntities.{ "$match" : { "$expr" : { "$eq" : [{ "$ceil" : "$Float" }, 9.0] } } }
            """);
    }

    public override async Task Floor_decimal()
    {
        await base.Floor_decimal();

        AssertMql(
            """
            BasicTypesEntities.{ "$match" : { "$expr" : { "$eq" : [{ "$floor" : "$Decimal" }, { "$numberDecimal" : "8" }] } } }
            """);
    }

    public override async Task Floor_double()
    {
        await base.Floor_double();

        AssertMql(
            """
            BasicTypesEntities.{ "$match" : { "$expr" : { "$eq" : [{ "$floor" : "$Double" }, 8.0] } } }
            """);
    }

    public override async Task Floor_float()
    {
#if EF10 || EF11
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: the driver's LINQ provider cannot run this query (Expression not supported: Floor(b.Float))
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.Floor_float());
            return;
        }
#endif

        await base.Floor_float();

        AssertMql(
            """
            BasicTypesEntities.{ "$match" : { "$expr" : { "$eq" : [{ "$floor" : "$Float" }, 8.0] } } }
            """);
    }

    public override async Task Exp()
    {
        await base.Exp();

        AssertMql(
            """
            BasicTypesEntities.{ "$match" : { "$expr" : { "$gt" : [{ "$exp" : "$Double" }, 1.0] } } }
            """);
    }

    public override async Task Exp_float()
    {
#if EF10 || EF11
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: the driver's LINQ provider cannot run this query (Expression not supported: Exp(b.Float))
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.Exp_float());
            return;
        }
#endif

        await base.Exp_float();

        AssertMql(
            """
            BasicTypesEntities.{ "$match" : { "$expr" : { "$gt" : [{ "$exp" : "$Float" }, 1.0] } } }
            """);
    }

    public override async Task Power()
    {
        await base.Power();

        AssertMql(
            """
            BasicTypesEntities.{ "$match" : { "$expr" : { "$eq" : [{ "$pow" : ["$Int", 2.0] }, 64.0] } } }
            """);
    }

    public override async Task Power_float()
    {
#if EF10 || EF11
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: the driver's LINQ provider cannot run this query (Expression not supported: Pow(b.Float, 2))
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.Power_float());
            return;
        }
#endif

        await base.Power_float();

        AssertMql(
            """
            BasicTypesEntities.{ "$match" : { "$and" : [{ "$expr" : { "$gt" : [{ "$pow" : ["$Float", 2.0] }, 73.0] } }, { "$expr" : { "$lt" : [{ "$pow" : ["$Float", 2.0] }, 74.0] } }] } }
            """);
    }
    public override async Task Round_decimal()
    {
        await base.Round_decimal();

        AssertMql(
            """
            BasicTypesEntities.{ "$match" : { "$expr" : { "$eq" : [{ "$round" : "$Decimal" }, { "$numberDecimal" : "9" }] } } }
            """,
            //
            """
            BasicTypesEntities.{ "$project" : { "_v" : { "$round" : "$Decimal" }, "_id" : 0 } }
            """);
    }

    public override async Task Round_double()
    {
        await base.Round_double();

        AssertMql(
            """
            BasicTypesEntities.{ "$match" : { "$expr" : { "$eq" : [{ "$round" : "$Double" }, 9.0] } } }
            """,
            //
            """
            BasicTypesEntities.{ "$project" : { "_v" : { "$round" : "$Double" }, "_id" : 0 } }
            """);
    }

    public override async Task Round_float()
    {
#if EF10 || EF11
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: the driver's LINQ provider cannot run this query (Expression not supported: Round(b.Float))
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.Round_float());
            return;
        }
#endif

        await base.Round_float();

        AssertMql(
            """
            BasicTypesEntities.{ "$match" : { "$expr" : { "$eq" : [{ "$round" : "$Float" }, 9.0] } } }
            """,
            //
            """
            BasicTypesEntities.{ "$project" : { "_v" : { "$round" : "$Float" }, "_id" : 0 } }
            """);
    }

    public override async Task Round_with_digits_decimal()
    {
        await base.Round_with_digits_decimal();

        AssertMql(
            """
            BasicTypesEntities.{ "$match" : { "$expr" : { "$eq" : [{ "$round" : ["$Decimal", 1] }, { "$numberDecimal" : "255.1" }] } } }
            """);
    }

    public override async Task Round_with_digits_double()
    {
        await base.Round_with_digits_double();

        AssertMql(
            """
            BasicTypesEntities.{ "$match" : { "$expr" : { "$eq" : [{ "$round" : ["$Double", 1] }, 255.09999999999999] } } }
            """);
    }

    public override async Task Round_with_digits_float()
    {
        await base.Round_with_digits_float();

        AssertMql(
            """
            BasicTypesEntities.{ "$match" : { "$expr" : { "$eq" : [{ "$round" : ["$Float", 1] }, 255.09999999999999] } } }
            """);
    }
    public override async Task Truncate_decimal()
    {
        await base.Truncate_decimal();

        AssertMql(
            """
            BasicTypesEntities.{ "$match" : { "$expr" : { "$eq" : [{ "$trunc" : "$Decimal" }, { "$numberDecimal" : "8" }] } } }
            """,
            //
            """
            BasicTypesEntities.{ "$project" : { "_v" : { "$trunc" : "$Decimal" }, "_id" : 0 } }
            """);
    }

    public override async Task Truncate_double()
    {
        await base.Truncate_double();

        AssertMql(
            """
            BasicTypesEntities.{ "$match" : { "$expr" : { "$eq" : [{ "$trunc" : "$Double" }, 8.0] } } }
            """,
            //
            """
            BasicTypesEntities.{ "$project" : { "_v" : { "$trunc" : "$Double" }, "_id" : 0 } }
            """);
    }

    public override async Task Truncate_float()
    {
#if EF10 || EF11
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: the driver's LINQ provider cannot run this query (Expression not supported: Truncate(b.Float))
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.Truncate_float());
            return;
        }
#endif

        await base.Truncate_float();

        AssertMql(
            """
            BasicTypesEntities.{ "$match" : { "$expr" : { "$eq" : [{ "$trunc" : "$Float" }, 8.0] } } }
            """,
            //
            """
            BasicTypesEntities.{ "$project" : { "_v" : { "$trunc" : "$Float" }, "_id" : 0 } }
            """);
    }
    public override async Task Truncate_project_and_order_by_it_twice()
    {
        await base.Truncate_project_and_order_by_it_twice();

        AssertMql(
            """
BasicTypesEntities.{ "$project" : { "_id" : 0, "_document" : "$$ROOT", "_key1" : { "$trunc" : "$Double" } } }, { "$sort" : { "_key1" : 1 } }, { "$replaceRoot" : { "newRoot" : "$_document" } }, { "$project" : { "_id" : 0, "_document" : "$$ROOT", "_key1" : { "$trunc" : "$Double" } } }, { "$sort" : { "_key1" : 1 } }, { "$replaceRoot" : { "newRoot" : "$_document" } }, { "$project" : { "A" : { "$trunc" : "$Double" }, "_id" : 0 } }
""");
    }

    public override async Task Truncate_project_and_order_by_it_twice2()
    {
        await base.Truncate_project_and_order_by_it_twice2();

        AssertMql(
            """
BasicTypesEntities.{ "$project" : { "_id" : 0, "_document" : "$$ROOT", "_key1" : { "$trunc" : "$Double" } } }, { "$sort" : { "_key1" : 1 } }, { "$replaceRoot" : { "newRoot" : "$_document" } }, { "$project" : { "_id" : 0, "_document" : "$$ROOT", "_key1" : { "$trunc" : "$Double" } } }, { "$sort" : { "_key1" : -1 } }, { "$replaceRoot" : { "newRoot" : "$_document" } }, { "$project" : { "A" : { "$trunc" : "$Double" }, "_id" : 0 } }
""");
    }

    public override async Task Truncate_project_and_order_by_it_twice3()
    {
        await base.Truncate_project_and_order_by_it_twice3();

        AssertMql(
            """
BasicTypesEntities.{ "$project" : { "_id" : 0, "_document" : "$$ROOT", "_key1" : { "$trunc" : "$Double" }, "_key2" : { "$trunc" : "$Double" } } }, { "$sort" : { "_key1" : -1, "_key2" : 1 } }, { "$replaceRoot" : { "newRoot" : "$_document" } }, { "$project" : { "A" : { "$trunc" : "$Double" }, "_id" : 0 } }
""");
    }
    public override async Task Log()
    {
        await base.Log();

        AssertMql(
            """
            BasicTypesEntities.{ "$match" : { "$and" : [{ "Double" : { "$gt" : 0.0 } }, { "$expr" : { "$ne" : [{ "$ln" : "$Double" }, 0.0] } }] } }
            """);
    }

    public override async Task Log_float()
    {
#if EF10 || EF11
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: the driver's LINQ provider cannot run this query (Expression not supported: Log(b.Float))
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.Log_float());
            return;
        }
#endif

        await base.Log_float();

        AssertMql(
            """
            BasicTypesEntities.{ "$match" : { "$and" : [{ "Float" : { "$gt" : 0.0 } }, { "$expr" : { "$ne" : [{ "$ln" : "$Float" }, 0.0] } }] } }
            """);
    }

    public override async Task Log_with_newBase()
    {
        await base.Log_with_newBase();

        AssertMql(
            """
            BasicTypesEntities.{ "$match" : { "$and" : [{ "Double" : { "$gt" : 0.0 } }, { "$expr" : { "$ne" : [{ "$log" : ["$Double", 7.0] }, 0.0] } }] } }
            """);
    }

    public override async Task Log_with_newBase_float()
    {
#if EF10 || EF11
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: the driver's LINQ provider cannot run this query (Expression not supported: Log(b.Float, 7))
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.Log_with_newBase_float());
            return;
        }
#endif

        await base.Log_with_newBase_float();

        AssertMql(
            """
            BasicTypesEntities.{ "$match" : { "$and" : [{ "Float" : { "$gt" : 0.0 } }, { "$expr" : { "$ne" : [{ "$log" : ["$Float", 7.0] }, 0.0] } }] } }
            """);
    }

    public override async Task Log10()
    {
        await base.Log10();

        AssertMql(
            """
            BasicTypesEntities.{ "$match" : { "$and" : [{ "Double" : { "$gt" : 0.0 } }, { "$expr" : { "$ne" : [{ "$log10" : "$Double" }, 0.0] } }] } }
            """);
    }

    public override async Task Log10_float()
    {
#if EF10 || EF11
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: the driver's LINQ provider cannot run this query (Expression not supported: Log10(b.Float))
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.Log10_float());
            return;
        }
#endif

        await base.Log10_float();

        AssertMql(
            """
            BasicTypesEntities.{ "$match" : { "$and" : [{ "Float" : { "$gt" : 0.0 } }, { "$expr" : { "$ne" : [{ "$log10" : "$Float" }, 0.0] } }] } }
            """);
    }

    public override async Task Log2()
    {
#if EF10 || EF11
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: the driver's LINQ provider cannot run this query (Expression not supported: Log2(b.Double))
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.Log2());
            return;
        }
#endif

        await base.Log2();

        AssertMql(
            """
            BasicTypesEntities.{ "$match" : { "$and" : [{ "Double" : { "$gt" : 0.0 } }, { "$expr" : { "$ne" : [{ "$log" : ["$Double", 2] }, 0.0] } }] } }
            """);
    }
    public override async Task Sqrt()
    {
        await base.Sqrt();

        AssertMql(
            """
            BasicTypesEntities.{ "$match" : { "$and" : [{ "Double" : { "$gt" : 0.0 } }, { "$expr" : { "$gt" : [{ "$sqrt" : "$Double" }, 0.0] } }] } }
            """);
    }

    public override async Task Sqrt_float()
    {
#if EF10 || EF11
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: the driver's LINQ provider cannot run this query (Expression not supported: Sqrt(b.Float))
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.Sqrt_float());
            return;
        }
#endif

        await base.Sqrt_float();

        AssertMql(
            """
            BasicTypesEntities.{ "$match" : { "$and" : [{ "Float" : { "$gt" : 0.0 } }, { "$expr" : { "$gt" : [{ "$sqrt" : "$Float" }, 0.0] } }] } }
            """);
    }
#if EF11
    public override async Task Sign_decimal()
    {
#if EF11
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: the driver's LINQ provider cannot run this query (Expression not supported: Sign(b.Decimal))
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.Sign_decimal());
            return;
        }
#endif

        await base.Sign_decimal();

        AssertMql(
            """
            BasicTypesEntities.{ "$match" : { "$expr" : { "$gt" : [{ "$switch" : { "branches" : [{ "case" : { "$gt" : ["$Decimal", 0] }, "then" : 1 }, { "case" : { "$lt" : ["$Decimal", 0] }, "then" : -1 }], "default" : 0 } }, 0] } } }
            """,
            //
            """
            BasicTypesEntities.{ "$project" : { "_v" : { "$switch" : { "branches" : [{ "case" : { "$gt" : ["$Decimal", 0] }, "then" : 1 }, { "case" : { "$lt" : ["$Decimal", 0] }, "then" : -1 }], "default" : 0 } }, "_id" : 0 } }
            """);
    }

    public override async Task Sign_int()
    {
#if EF11
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: the driver's LINQ provider cannot run this query (Expression not supported: Sign(b.Int))
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.Sign_int());
            return;
        }
#endif

        await base.Sign_int();

        AssertMql(
            """
            BasicTypesEntities.{ "$match" : { "$expr" : { "$gt" : [{ "$switch" : { "branches" : [{ "case" : { "$gt" : ["$Int", 0] }, "then" : 1 }, { "case" : { "$lt" : ["$Int", 0] }, "then" : -1 }], "default" : 0 } }, 0] } } }
            """,
            //
            """
            BasicTypesEntities.{ "$project" : { "_v" : { "$switch" : { "branches" : [{ "case" : { "$gt" : ["$Int", 0] }, "then" : 1 }, { "case" : { "$lt" : ["$Int", 0] }, "then" : -1 }], "default" : 0 } }, "_id" : 0 } }
            """);
    }

#endif
    public override async Task Sign()
    {
#if EF10 || EF11
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: the driver's LINQ provider cannot run this query (Expression not supported: Sign(b.Double))
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.Sign());
            return;
        }
#endif

        await base.Sign();

#if EF11
        AssertMql(
            """
            BasicTypesEntities.{ "$match" : { "$expr" : { "$gt" : [{ "$switch" : { "branches" : [{ "case" : { "$gt" : ["$Double", 0] }, "then" : 1 }, { "case" : { "$lt" : ["$Double", 0] }, "then" : -1 }], "default" : 0 } }, 0] } } }
            """,
            //
            """
            BasicTypesEntities.{ "$project" : { "_v" : { "$switch" : { "branches" : [{ "case" : { "$gt" : ["$Double", 0] }, "then" : 1 }, { "case" : { "$lt" : ["$Double", 0] }, "then" : -1 }], "default" : 0 } }, "_id" : 0 } }
            """);
#else
        AssertMql(
            """
            BasicTypesEntities.{ "$match" : { "$expr" : { "$gt" : [{ "$switch" : { "branches" : [{ "case" : { "$gt" : ["$Double", 0] }, "then" : 1 }, { "case" : { "$lt" : ["$Double", 0] }, "then" : -1 }], "default" : 0 } }, 0] } } }
            """);
#endif
    }

    public override async Task Sign_float()
    {
#if EF10 || EF11
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: the driver's LINQ provider cannot run this query (Expression not supported: Sign(b.Float))
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.Sign_float());
            return;
        }
#endif

        await base.Sign_float();

#if EF11
        AssertMql(
            """
            BasicTypesEntities.{ "$match" : { "$expr" : { "$gt" : [{ "$switch" : { "branches" : [{ "case" : { "$gt" : ["$Float", 0] }, "then" : 1 }, { "case" : { "$lt" : ["$Float", 0] }, "then" : -1 }], "default" : 0 } }, 0] } } }
            """,
            //
            """
            BasicTypesEntities.{ "$project" : { "_v" : { "$switch" : { "branches" : [{ "case" : { "$gt" : ["$Float", 0] }, "then" : 1 }, { "case" : { "$lt" : ["$Float", 0] }, "then" : -1 }], "default" : 0 } }, "_id" : 0 } }
            """);
#else
        AssertMql(
            """
            BasicTypesEntities.{ "$match" : { "$expr" : { "$gt" : [{ "$switch" : { "branches" : [{ "case" : { "$gt" : ["$Float", 0] }, "then" : 1 }, { "case" : { "$lt" : ["$Float", 0] }, "then" : -1 }], "default" : 0 } }, 0] } } }
            """);
#endif
    }
    public override async Task Max()
    {
#if EF10 || EF11
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: the driver's LINQ provider cannot run this query (Expression not supported: Max(b.Int, (Convert(b.Short, Int32) - 3)))
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.Max());
            return;
        }
#endif

        await base.Max();

        AssertMql(
            """
            BasicTypesEntities.{ "$match" : { "$expr" : { "$eq" : [{ "$max" : ["$Int", { "$subtract" : ["$Short", 3] }] }, "$Int"] } } }
            """);
    }

    public override async Task Max_nested()
    {
#if EF10 || EF11
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: the driver's LINQ provider cannot run this query (Expression not supported: Max((Convert(b.Short, Int32) - 3), Max(b.Int, 1)))
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.Max_nested());
            return;
        }
#endif

        await base.Max_nested();

        AssertMql(
            """
            BasicTypesEntities.{ "$match" : { "$expr" : { "$eq" : [{ "$max" : [{ "$subtract" : ["$Short", 3] }, { "$max" : ["$Int", 1] }] }, "$Int"] } } }
            """);
    }

    public override async Task Max_nested_twice()
    {
#if EF10 || EF11
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: the driver's LINQ provider cannot run this query (Expression not supported: Max(Max(1, Max(b.Int, 2)), (Convert(b.Short, Int32) - 3)))
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.Max_nested_twice());
            return;
        }
#endif

        await base.Max_nested_twice();

        AssertMql(
            """
            BasicTypesEntities.{ "$match" : { "$expr" : { "$eq" : [{ "$max" : [{ "$max" : [1, { "$max" : ["$Int", 2] }] }, { "$subtract" : ["$Short", 3] }] }, "$Int"] } } }
            """);
    }

    public override async Task Min()
    {
#if EF10 || EF11
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: the driver's LINQ provider cannot run this query (Expression not supported: Min(b.Int, (Convert(b.Short, Int32) + 3)))
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.Min());
            return;
        }
#endif

        await base.Min();

        AssertMql(
            """
            BasicTypesEntities.{ "$match" : { "$expr" : { "$eq" : [{ "$min" : ["$Int", { "$add" : ["$Short", 3] }] }, "$Int"] } } }
            """);
    }

    public override async Task Min_nested()
    {
#if EF10 || EF11
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: the driver's LINQ provider cannot run this query (Expression not supported: Min((Convert(b.Short, Int32) + 3), Min(b.Int, 99999)))
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.Min_nested());
            return;
        }
#endif

        await base.Min_nested();

        AssertMql(
            """
            BasicTypesEntities.{ "$match" : { "$expr" : { "$eq" : [{ "$min" : [{ "$add" : ["$Short", 3] }, { "$min" : ["$Int", 99999] }] }, "$Int"] } } }
            """);
    }

    public override async Task Min_nested_twice()
    {
#if EF10 || EF11
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: the driver's LINQ provider cannot run this query (Expression not supported: Min(Min(99999, Min(b.Int, 99998)), (Convert(b.Short, Int32) + 3)))
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.Min_nested_twice());
            return;
        }
#endif

        await base.Min_nested_twice();

        AssertMql(
            """
            BasicTypesEntities.{ "$match" : { "$expr" : { "$eq" : [{ "$min" : [{ "$min" : [99999, { "$min" : ["$Int", 99998] }] }, { "$add" : ["$Short", 3] }] }, "$Int"] } } }
            """);
    }
    public override async Task Degrees()
    {
#if EF10 || EF11
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: the driver's LINQ provider cannot run this query (Expression not supported: RadiansToDegrees(b.Double))
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.Degrees());
            return;
        }
#endif

        await base.Degrees();

        AssertMql(
            """
            BasicTypesEntities.{ "$match" : { "$expr" : { "$gt" : [{ "$radiansToDegrees" : "$Double" }, 0.0] } } }
            """);
    }

    public override async Task Degrees_float()
    {
#if EF10 || EF11
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: the driver's LINQ provider cannot run this query (Expression not supported: RadiansToDegrees(b.Float))
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.Degrees_float());
            return;
        }
#endif

        await base.Degrees_float();

        AssertMql(
            """
            BasicTypesEntities.{ "$match" : { "$expr" : { "$gt" : [{ "$radiansToDegrees" : "$Float" }, 0.0] } } }
            """);
    }

    public override async Task Radians()
    {
#if EF10 || EF11
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: the driver's LINQ provider cannot run this query (Expression not supported: DegreesToRadians(b.Double))
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.Radians());
            return;
        }
#endif

        await base.Radians();

        AssertMql(
            """
            BasicTypesEntities.{ "$match" : { "$expr" : { "$gt" : [{ "$degreesToRadians" : "$Double" }, 0.0] } } }
            """);
    }

    public override async Task Radians_float()
    {
#if EF10 || EF11
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: the driver's LINQ provider cannot run this query (Expression not supported: DegreesToRadians(b.Float))
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.Radians_float());
            return;
        }
#endif

        await base.Radians_float();

        AssertMql(
            """
            BasicTypesEntities.{ "$match" : { "$expr" : { "$gt" : [{ "$degreesToRadians" : "$Float" }, 0.0] } } }
            """);
    }

    public override async Task Acos()
    {
        await base.Acos();

        AssertMql(
            """
BasicTypesEntities.{ "$match" : { "$and" : [{ "Double" : { "$gte" : -1.0 } }, { "Double" : { "$lte" : 1.0 } }, { "$expr" : { "$gt" : [{ "$acos" : "$Double" }, 1.0] } }] } }
""");
    }

    public override async Task Acos_float()
    {
#if EF10 || EF11
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: the driver's LINQ provider cannot run this query (Expression not supported: Acos(b.Float))
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.Acos_float());
            return;
        }
#endif

        await base.Acos_float();

        AssertMql(
            """
            BasicTypesEntities.{ "$match" : { "$and" : [{ "Float" : { "$gte" : -1.0, "$lte" : 1.0 } }, { "$expr" : { "$gt" : [{ "$acos" : "$Float" }, 0.0] } }] } }
            """);
    }
    public override async Task Acosh()
    {
        // .NET's Math.Acosh returns NaN for x < 1 (row excluded), but MongoDB's $acosh throws a server error, and
        // the seed data includes -8.5. Same operator on every translation path, so this can't pass on this data.
        var exception = await Assert.ThrowsAsync<MongoCommandException>(() => base.Acosh());
        Assert.Contains("cannot apply $acosh", exception.Message);
    }
    public override async Task Asin()
    {
        await base.Asin();

        AssertMql(
            """
BasicTypesEntities.{ "$match" : { "$and" : [{ "Double" : { "$gte" : -1.0 } }, { "Double" : { "$lte" : 1.0 } }, { "$expr" : { "$gt" : [{ "$asin" : "$Double" }, -1.7976931348623157E+308] } }] } }
""");
    }

    public override async Task Asin_float()
    {
#if EF10 || EF11
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: the driver's LINQ provider cannot run this query (Expression not supported: Asin(b.Float))
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.Asin_float());
            return;
        }
#endif

        await base.Asin_float();

        AssertMql(
            """
            BasicTypesEntities.{ "$match" : { "$and" : [{ "Float" : { "$gte" : -1.0, "$lte" : 1.0 } }, { "$expr" : { "$gt" : [{ "$toDouble" : { "$asin" : "$Float" } }, -1.7976931348623157E+308] } }] } }
            """);
    }

    public override async Task Asinh()
    {
        await base.Asinh();

        AssertMql(
            """
            BasicTypesEntities.{ "$match" : { "$expr" : { "$gt" : [{ "$asinh" : "$Double" }, 0.0] } } }
            """);
    }

    public override async Task Atan()
    {
        await base.Atan();

        AssertMql(
            """
            BasicTypesEntities.{ "$match" : { "$expr" : { "$gt" : [{ "$atan" : "$Double" }, 0.0] } } }
            """);
    }

    public override async Task Atan_float()
    {
#if EF10 || EF11
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: the driver's LINQ provider cannot run this query (Expression not supported: Atan(b.Float))
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.Atan_float());
            return;
        }
#endif

        await base.Atan_float();

        AssertMql(
            """
            BasicTypesEntities.{ "$match" : { "$expr" : { "$gt" : [{ "$atan" : "$Float" }, 0.0] } } }
            """);
    }
    public override async Task Atanh()
    {
        // Same domain mismatch as Acosh: $atanh throws outside [-1, 1] (seed has 8.6); Math.Atanh returns NaN.
        var exception = await Assert.ThrowsAsync<MongoCommandException>(() => base.Atanh());
        Assert.Contains("cannot apply $atanh", exception.Message);
    }
    public override async Task Atan2()
    {
        await base.Atan2();

        AssertMql(
            """
            BasicTypesEntities.{ "$match" : { "$expr" : { "$gt" : [{ "$atan2" : ["$Double", 1.0] }, 0.0] } } }
            """);
    }

    public override async Task Atan2_float()
    {
#if EF10 || EF11
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: the driver's LINQ provider cannot run this query (Expression not supported: Atan2(b.Float, 1))
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.Atan2_float());
            return;
        }
#endif

        await base.Atan2_float();

        AssertMql(
            """
            BasicTypesEntities.{ "$match" : { "$expr" : { "$gt" : [{ "$atan2" : ["$Float", 1.0] }, 0.0] } } }
            """);
    }
    public override async Task Cos()
    {
        await base.Cos();

        AssertMql(
            """
            BasicTypesEntities.{ "$match" : { "$expr" : { "$gt" : [{ "$cos" : "$Double" }, 0.0] } } }
            """);
    }

    public override async Task Cos_float()
    {
#if EF10 || EF11
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: the driver's LINQ provider cannot run this query (Expression not supported: Cos(b.Float))
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.Cos_float());
            return;
        }
#endif

        await base.Cos_float();

        AssertMql(
            """
            BasicTypesEntities.{ "$match" : { "$expr" : { "$gt" : [{ "$cos" : "$Float" }, 0.0] } } }
            """);
    }

    public override async Task Cosh()
    {
        await base.Cosh();

        AssertMql(
            """
            BasicTypesEntities.{ "$match" : { "$expr" : { "$gt" : [{ "$cosh" : "$Double" }, 0.0] } } }
            """);
    }

    public override async Task Sin()
    {
        await base.Sin();

        AssertMql(
            """
            BasicTypesEntities.{ "$match" : { "$expr" : { "$gt" : [{ "$sin" : "$Double" }, 0.0] } } }
            """);
    }

    public override async Task Sin_float()
    {
#if EF10 || EF11
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: the driver's LINQ provider cannot run this query (Expression not supported: Sin(b.Float))
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.Sin_float());
            return;
        }
#endif

        await base.Sin_float();

        AssertMql(
            """
            BasicTypesEntities.{ "$match" : { "$expr" : { "$gt" : [{ "$sin" : "$Float" }, 0.0] } } }
            """);
    }

    public override async Task Sinh()
    {
        await base.Sinh();

        AssertMql(
            """
            BasicTypesEntities.{ "$match" : { "$expr" : { "$gt" : [{ "$sinh" : "$Double" }, 0.0] } } }
            """);
    }

    public override async Task Tan()
    {
        await base.Tan();

        AssertMql(
            """
            BasicTypesEntities.{ "$match" : { "$expr" : { "$gt" : [{ "$tan" : "$Double" }, 0.0] } } }
            """);
    }

    public override async Task Tan_float()
    {
#if EF10 || EF11
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: the driver's LINQ provider cannot run this query (Expression not supported: Tan(b.Float))
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.Tan_float());
            return;
        }
#endif

        await base.Tan_float();

        AssertMql(
            """
            BasicTypesEntities.{ "$match" : { "$expr" : { "$gt" : [{ "$tan" : "$Float" }, 0.0] } } }
            """);
    }

    public override async Task Tanh()
    {
        await base.Tanh();

        AssertMql(
            """
            BasicTypesEntities.{ "$match" : { "$expr" : { "$gt" : [{ "$tanh" : "$Double" }, 0.0] } } }
            """);
    }

    /// <summary>
    /// The upstream seed data has no midpoint that distinguishes <see cref="MidpointRounding.ToEven"/> (8.5 → 8)
    /// from <see cref="MidpointRounding.AwayFromZero"/> (8.5 → 9). <c>b.Double - b.Double + 8.5</c> can't be folded
    /// client-side, so it exercises the server's <c>$round</c> on a real midpoint.
    /// </summary>
    [Fact]
    public async Task Round_agrees_with_dotnet_default_midpoint_rounding_for_a_genuine_midpoint_value()
    {
        await using var context = Fixture.CreateContext();

        var results = await context.Set<BasicTypesEntity>()
            .Select(b => Math.Round(b.Double - b.Double + 8.5))
            .ToListAsync();

        Assert.NotEmpty(results);
        Assert.All(results, r => Assert.Equal(Math.Round(8.5), r));
    }

    private void AssertMql(params string[] expected)
        => Fixture.TestMqlLoggerFactory.AssertBaseline(expected);
}

#endif
