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

#if !EF8

using MongoDB.EntityFrameworkCore.Query.Visitors;

namespace MongoDB.EntityFrameworkCore.UnitTests.Query;

public static class BulkTranslationFailureMaskingTests
{
    [Fact]
    public static void MaskLiterals_hides_string_and_numeric_constants_but_keeps_identifiers()
    {
        var masked = MongoShapedQueryCompilingExpressionVisitor.MaskLiterals(
            "Expression not supported: c.Aggregate([]).Where(o2 => ((o2.Status == \"SECRET \\\"x\\\" 1\") AndAlso (o2.Age > 42)) OrElse (o2.Price == 1.5E+3M)).Foo(7)");

        Assert.DoesNotContain("SECRET", masked);
        Assert.DoesNotContain("42", masked);
        Assert.DoesNotContain("1.5", masked);
        Assert.DoesNotContain("7)", masked);
        Assert.Contains("o2.Status", masked);
        Assert.Contains("Foo(?)", masked);
    }
}

#endif
