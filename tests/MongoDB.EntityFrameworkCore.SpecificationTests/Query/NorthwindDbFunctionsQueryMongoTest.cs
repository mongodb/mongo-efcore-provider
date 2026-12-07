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
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.TestUtilities;
using MongoDB.Driver.Linq;
#if !EF11
using Xunit.Abstractions;
#endif

namespace MongoDB.EntityFrameworkCore.SpecificationTests.Query;

public class NorthwindDbFunctionsQueryMongoTest
    : NorthwindDbFunctionsQueryTestBase<NorthwindQueryMongoFixture<NoopModelCustomizer>>
{
    public NorthwindDbFunctionsQueryMongoTest(
        NorthwindQueryMongoFixture<NoopModelCustomizer> fixture,
        ITestOutputHelper testOutputHelper)
        : base(fixture)
    {
        Fixture.TestMqlLoggerFactory.Clear();
    }

    [ConditionalFact]
    public virtual void Check_all_tests_overridden()
        => TestHelpers.AssertAllMethodsOverridden(GetType());

    public override async Task Like_literal(bool async)
    {
#if EF10 || EF8 || EF9 || EF11
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: translation of Like issue EF-222
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.Like_literal(async));
            return;
        }
#endif

        await base.Like_literal(async);

        AssertMql(
            """
Customers.{ "$match" : { "ContactName" : { "$regularExpression" : { "pattern" : "^.*M.*\\z", "options" : "is" } } } }, { "$count" : "v" }
""");
    }

    public override async Task Like_identity(bool async)
    {
        // Fails: translation of Like issue EF-222
        await AssertTranslationFailed(() =>
            base.Like_identity(async));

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

    public override async Task Like_literal_with_escape(bool async)
    {
        // Fails: translation of Like issue EF-222
        await AssertTranslationFailed(() =>
            base.Like_literal_with_escape(async));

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

    public override async Task Like_all_literals(bool async)
    {
#if EF10 || EF8 || EF9 || EF11
        if (MongoSpecTestHelpers.IsDriverLinq)
        {
            // Fails: translation of Like issue EF-222
            await MongoSpecTestHelpers.AssertDriverLinqFailsAsync(() => base.Like_all_literals(async));
            return;
        }
#endif

        await base.Like_all_literals(async);

        AssertMql(
            """
Customers.{ "$match" : { } }, { "$count" : "v" }
""");
    }

    public override async Task Like_all_literals_with_escape(bool async)
    {
        // Fails: translation of Like issue EF-222
        await MongoSpecTestHelpers.AssertNativeTranslationFailedAsync(
            () => base.Like_all_literals_with_escape(async), typeof(TargetInvocationException));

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

    public override async Task Random_return_less_than_1(bool async)
    {
        // EF-255: EF.Functions.Random() has no per-row server-side translation; refuse rather than evaluate it once.
        Assert.Contains(
            "Random",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => base.Random_return_less_than_1(async))).Message);

        AssertMql();
    }

    public override async Task Random_return_greater_than_0(bool async)
    {
        // EF-255: EF.Functions.Random() has no per-row server-side translation; refuse rather than evaluate it once.
        Assert.Contains(
            "Random",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => base.Random_return_greater_than_0(async))).Message);

        AssertMql();
    }

#endif

    private void AssertMql(params string[] expected)
        => Fixture.TestMqlLoggerFactory.AssertBaseline(expected);

    protected new static Task AssertTranslationFailed(Func<Task> query)
        => MongoSpecTestHelpers.AssertNativeTranslationFailedAsync(query);
}
