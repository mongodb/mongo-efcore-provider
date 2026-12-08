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
using System.Linq;
using System.Threading.Tasks;
using MongoDB.Driver;
using MongoDB.Driver.Linq;
using MongoDB.EntityFrameworkCore.Query.NativeTranslation;
using Xunit;
using Xunit.Sdk;

namespace MongoDB.EntityFrameworkCore.SpecificationTests.Query;

/// <summary>
/// Shared assertion helpers for the Northwind specification-test overrides.
/// </summary>
internal static class MongoSpecTestHelpers
{
    /// <summary>
    /// True when <c>MONGODB_EF_QUERY_PROVIDER=NativeOnly</c> (or the alias <c>MONGODB_EF_NATIVE_ONLY=1</c>) flips every
    /// spec context to <c>MongoQueryProvider.NativeOnly</c> (see <see cref="Utilities.MongoTestStore.AddProviderOptions"/>).
    /// Translation-failure baselines can differ: the driver-LINQ fallback may log a partial pipeline before failing,
    /// native-only may reject before logging. <c>MONGODB_EF_DIFFERENTIAL=1</c> (set only by the differential runner)
    /// makes this false so default-mode expectations are evaluated under both paths.
    /// </summary>
    internal static bool IsNativeOnly
        => FunctionalTests.Utilities.TestQueryProvider.IsNativeOnly;

    /// <summary>
    /// True when the spec contexts run under <c>MongoQueryProvider.DriverLinq</c>, the default unless
    /// <c>MONGODB_EF_QUERY_PROVIDER</c> selects a native mode. Tests the driver's LINQ provider cannot translate assert
    /// that failure here, and keep their native expectation for the native modes.
    /// </summary>
    internal static bool IsDriverLinq
        => FunctionalTests.Utilities.TestQueryProvider.IsDriverLinq;

    /// <summary>
    /// True for the exceptions a not-yet-translatable query legitimately throws: the native translator's
    /// <see cref="NativeTranslationNotSupportedException"/>, the driver's <see cref="ExpressionNotSupportedException"/>,
    /// or an <see cref="InvalidOperationException"/> that is EF's "The LINQ expression ... could not be translated"
    /// failure, EF's "Calling 'ShapedQueryExpression.VisitChildren' is not allowed" (the projection binder could not
    /// handle a shaper) or the provider's "Unsupported cross-DbSet query" guard. Any other
    /// <see cref="InvalidOperationException"/> (e.g. a materialization bug) is not accepted.
    /// </summary>
    private static bool IsTranslationFailure(Exception exception)
        => exception is NativeTranslationNotSupportedException or ExpressionNotSupportedException
            || exception is InvalidOperationException
            {
                Message: var message
            }
            && (message.StartsWith("The LINQ expression ", StringComparison.Ordinal)
                // EF11's "NonQueryTranslationFailed" (bulk ExecuteUpdate/ExecuteDelete) carries the details as the inner exception.
                || message.StartsWith("The following 'ExecuteUpdate' or 'ExecuteDelete' expression could not be translated", StringComparison.Ordinal)
                || message.Contains("ShapedQueryExpression.VisitChildren", StringComparison.Ordinal)
                || message.Contains("Unsupported cross-DbSet query", StringComparison.Ordinal));

    /// <summary>
    /// Asserts that <paramref name="query"/> fails as a translation failure rather than returning (possibly wrong)
    /// data: <see cref="NativeTranslationNotSupportedException"/> under <c>NativeOnly</c>; EF's translation-failure
    /// <see cref="InvalidOperationException"/> (see <see cref="IsTranslationFailure"/>) or driver
    /// <see cref="ExpressionNotSupportedException"/> under <c>Native</c>. <paramref name="additionalAcceptedTypes"/> adds types a suite's fallback genuinely throws (e.g.
    /// <see cref="ArgumentException"/>/<see cref="FormatException"/> for GroupBy). xUnit assertion exceptions are never
    /// accepted, so a wrong-data regression still fails.
    /// </summary>
    internal static async Task AssertNativeTranslationFailedAsync(
        Func<Task> query, params Type[] additionalAcceptedTypes)
    {
        var exception = await Assert.ThrowsAnyAsync<Exception>(query);
        if (IsTranslationFailure(exception))
        {
            return;
        }

        foreach (var acceptedType in additionalAcceptedTypes)
        {
            if (acceptedType.IsInstanceOfType(exception))
            {
                return;
            }
        }

        throw new XunitException(
            $"Expected a translation failure but the query threw {exception.GetType()}: {exception.Message}");
    }

    /// <summary>
    /// Asserts that <paramref name="query"/> fails under <see cref="IsDriverLinq"/>, where the driver's LINQ provider cannot run it.
    /// Like <see cref="AssertNativeTranslationFailedAsync"/>, only a translation failure (see <see cref="IsTranslationFailure"/>) is
    /// accepted, plus any of <paramref name="additionalAcceptedTypes"/> for the runtime failure a test's gap genuinely produces (e.g.
    /// <see cref="FormatException"/> for a failed deserialization). An unrelated provider bug such as a
    /// <see cref="NullReferenceException"/>, or a test assertion failure from a query that ran and returned the wrong rows, still fails
    /// the test.
    /// </summary>
    internal static async Task AssertDriverLinqFailsAsync(Func<Task> query, params Type[] additionalAcceptedTypes)
    {
        var exception = await ExpectDriverLinqFailureAsync(query);
        if (IsTranslationFailure(exception) || additionalAcceptedTypes.Any(t => t.IsInstanceOfType(exception)))
        {
            return;
        }

        throw new XunitException(
            $"Expected a translation failure but the query threw {exception.GetType()}: {exception.Message}", exception);
    }

    /// <summary>
    /// As <see cref="AssertDriverLinqFailsAsync(Func{Task}, Type[])"/>, for a gap that surfaces as a failure whose type is too generic
    /// to pin (e.g. <see cref="InvalidOperationException"/>): any exception whose message contains
    /// <paramref name="expectedMessage"/> is accepted.
    /// </summary>
    internal static async Task AssertDriverLinqFailsAsync(Func<Task> query, string expectedMessage)
    {
        var exception = await ExpectDriverLinqFailureAsync(query);
        if (IsTranslationFailure(exception) || exception.Message.Contains(expectedMessage, StringComparison.Ordinal))
        {
            return;
        }

        throw new XunitException(
            $"Expected a failure containing '{expectedMessage}' but the query threw {exception.GetType()}: {exception.Message}", exception);
    }

    private static async Task<Exception> ExpectDriverLinqFailureAsync(Func<Task> query)
    {
        var exception = await Record.ExceptionAsync(query);
        if (exception is null)
        {
            throw new XunitException("Expected the driver's LINQ provider to fail this query, but it ran.");
        }

        if (exception is XunitException)
        {
            throw new XunitException(
                $"Expected a translation or runtime failure but the query failed an assertion: {exception.Message}", exception);
        }

        // A dead or unreachable server is not the driver failing to translate the query, and must not turn the test green.
        if (exception is TimeoutException or OperationCanceledException or MongoConnectionException or System.Net.Sockets.SocketException)
        {
            throw new XunitException(
                $"Expected a translation or runtime failure but the server was unreachable: {exception.GetType()}: {exception.Message}",
                exception);
        }

        return exception;
    }

    /// <summary>
    /// Synchronous counterpart of <see cref="AssertNativeTranslationFailedAsync"/>, for the handful of
    /// non-async Northwind test overrides.
    /// </summary>
    internal static void AssertNativeTranslationFailed(Action query, params Type[] additionalAcceptedTypes)
    {
        var exception = Assert.ThrowsAny<Exception>(query);
        if (IsTranslationFailure(exception))
        {
            return;
        }

        foreach (var acceptedType in additionalAcceptedTypes)
        {
            if (acceptedType.IsInstanceOfType(exception))
            {
                return;
            }
        }

        throw new XunitException(
            $"Expected a translation failure but the query threw {exception.GetType()}: {exception.Message}");
    }

    /// <summary>
    /// Asserts that <paramref name="query"/> is rejected as an unsupported cross-<c>DbSet</c> query: an
    /// <see cref="InvalidOperationException"/> ("Unsupported cross-DbSet query between") under driver-LINQ, or
    /// <see cref="NativeTranslationNotSupportedException"/> under native-only.
    /// </summary>
    internal static async Task AssertNoMultiCollectionQuerySupportAsync(Func<Task> query)
    {
        var exception = await Assert.ThrowsAnyAsync<Exception>(query);
        if (exception is NativeTranslationNotSupportedException)
        {
            return;
        }

        Assert.Contains("Unsupported cross-DbSet query between", Assert.IsType<InvalidOperationException>(exception).Message);
    }
}
