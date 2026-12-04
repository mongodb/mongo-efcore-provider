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

using Microsoft.EntityFrameworkCore;
using MongoDB.Driver;
using MongoDB.EntityFrameworkCore.Extensions;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Serialization;

internal static class NonUtcDateTimeTestHelpers
{
    public static readonly DateTime Unspecified = new(2008, 10, 24, 12, 0, 0, DateTimeKind.Unspecified);
    public static readonly DateTime Local = new(2008, 10, 24, 12, 0, 0, DateTimeKind.Local);
    public static readonly DateTime Utc = new(2008, 10, 24, 12, 0, 0, DateTimeKind.Utc);

    public static void AssertRejected(Action action, string? expectedFragment = null)
    {
        // The driver may wrap what the serializer throws, so look for ours anywhere in the chain.
        var exception = Record.Exception(action);
        Assert.NotNull(exception);
        AssertIsRejection(exception, expectedFragment);
    }

    public static async Task AssertRejectedAsync(Func<Task> action, string? expectedFragment = null)
    {
        var exception = await Record.ExceptionAsync(action);
        Assert.NotNull(exception);
        AssertIsRejection(exception, expectedFragment);
    }

    private static void AssertIsRejection(Exception exception, string? expectedFragment)
    {
        for (var e = exception; e != null; e = e.InnerException)
        {
            // "Cannot write DateTime" is specific to the rejection: other messages mention AllowNonUtcDateTimes too (for example
            // the one for changing the option on a shared internal service provider).
            if (e is InvalidOperationException && e.Message.Contains("Cannot write DateTime"))
            {
                if (expectedFragment != null)
                {
                    Assert.Contains(expectedFragment, e.Message);
                }

                return;
            }
        }

        Assert.Fail($"Expected the non-Utc DateTime rejection but got: {exception}");
    }

    public static Action<DbContextOptionsBuilder> AllowNonUtc<T>(IMongoCollection<T> collection)
        => o => o.UseMongoDB(
            collection.Database.Client, collection.Database.DatabaseNamespace.DatabaseName, m => m.AllowNonUtcDateTimes());
}
