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

// MongoNonQueryExpression.AffectedSetNeutralDefinitions is a hand-picked list of QueryableMethods constants
// (only available on EF9+, hence the #if !EF8 on the whole file). Naming the wrong constant -- or dropping one
// -- would silently shrink or corrupt the admitted set with no compile error. This pins the set's exact
// membership against the same canonical constants ClassifyBulkSource/BuildFilter consult, and separately pins
// that definition-based matching (not name-based) is what is actually used, via a real indexed-Where overload
// that name-matching alone would have wrongly admitted.

#if !EF8

using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using Microsoft.EntityFrameworkCore.Query;
using MongoDB.EntityFrameworkCore.Query.Expressions;

namespace MongoDB.EntityFrameworkCore.UnitTests.Query;

public static class AffectedSetNeutralDefinitionsTests
{
    private class Widget
    {
        public int Id { get; set; }
        public int Quantity { get; set; }
    }

    [Fact]
    public static void Contains_exactly_the_seven_canonical_operator_constants()
    {
        var expected = new HashSet<MethodInfo>
        {
            QueryableMethods.OrderBy, QueryableMethods.OrderByDescending,
            QueryableMethods.ThenBy, QueryableMethods.ThenByDescending,
            QueryableMethods.Order, QueryableMethods.OrderDescending,
            QueryableMethods.Distinct
        };

        Assert.Equal(expected, MongoNonQueryExpression.AffectedSetNeutralDefinitions);
    }

    [Fact]
    public static void Does_not_contain_the_indexed_Where_overload()
    {
        // Queryable.Where(source, (item, index) => ...) is a different operator with different semantics and
        // must never be treated as affected-set-neutral (or scoping) by definition-based matching. Build the
        // MethodInfo the same way ClassifyBulkSource/BuildFilter would encounter it -- from a real call --
        // rather than guessing at overload-resolution rules by hand.
        var indexedWhereCall = (MethodCallExpression)Queryable.Where(
            Enumerable.Empty<Widget>().AsQueryable(), (Expression<Func<Widget, int, bool>>)((w, i) => i == 0)).Expression;
        var indexedWhereDefinition = indexedWhereCall.Method.GetGenericMethodDefinition();

        Assert.False(MongoNonQueryExpression.IsAffectedSetNeutral(indexedWhereDefinition));
    }
}

#endif
