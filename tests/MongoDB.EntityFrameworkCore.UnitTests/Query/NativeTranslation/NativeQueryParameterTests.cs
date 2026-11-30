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

using System;
using System.Linq.Expressions;
using MongoDB.EntityFrameworkCore.Query.NativeTranslation;

namespace MongoDB.EntityFrameworkCore.UnitTests.Query.NativeTranslation;

public class NativeQueryParameterTests
{
    [Theory]
    [InlineData("filtered", 0)]
    [InlineData("runtime", 1)]
    public void Synthetic_names_keep_the_EF_prefix_and_cannot_equal_a_name_EF_derives_from_a_variable(string kind, int index)
    {
        var name = NativeQueryParameter.CreateSyntheticName(kind, index);

        Assert.StartsWith("__", name);
        // EF names a captured variable __{identifier}_{index}; '$' can't occur in a C# identifier.
        Assert.Contains("$", name);
        Assert.NotEqual($"__mongoef_{kind}_{index}", name);
        Assert.NotEqual($"__mongo_{kind}_{index}", name);
    }

    [Fact]
    public void Runtime_clock_parameters_get_collision_proof_names()
    {
        var parameter = MongoExpressionTranslator.TryCreateRuntimeClockParameter(
            Expression.Property(null, typeof(DateTime), nameof(DateTime.UtcNow)), null);

        Assert.NotNull(parameter);
        Assert.Contains("$", parameter.Name);
    }
}
