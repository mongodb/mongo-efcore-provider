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

// Server-free coverage for the transaction-unsupported classification and error mapping used by two-phase
// bulk operations. The end-to-end path needs a standalone (non-replica-set) deployment, which CI and local
// runs (atlas-local) don't provide, so there is deliberately no functional test for it -- see the note where
// ExecuteDeleteTests would otherwise have one. IsTransactionsUnsupported and MapBulkTransactionFailure are
// pure functions and have no such constraint, so this is where the behaviour is actually pinned.

#if !EF8

using System.Net;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.Driver.Core.Clusters;
using MongoDB.Driver.Core.Connections;
using MongoDB.Driver.Core.Servers;
using MongoDB.EntityFrameworkCore.Storage;

namespace MongoDB.EntityFrameworkCore.UnitTests.Storage;

public static class BulkTransactionErrorClassificationTests
{
    private static MongoCommandException CommandException(int code, string message)
    {
        var connectionId = new ConnectionId(new ServerId(new ClusterId(), new DnsEndPoint("localhost", 27017)));
        var command = new BsonDocument("ok", 0);
        var result = new BsonDocument { { "ok", 0 }, { "code", code }, { "errmsg", message } };
        return new MongoCommandException(connectionId, message, command, result);
    }

    [Fact]
    public static void Classifies_NotSupportedException_from_provider_transaction_startup()
    {
        var exception = new NotSupportedException(
            "The current MongoDB deployment does not support transactions.");

        Assert.True(MongoBulkOperationExecutor.IsTransactionsUnsupported(exception));
    }

    [Fact]
    public static void Classifies_transaction_numbers_message_on_a_MongoException()
    {
        var exception = new MongoException(
            "Transaction numbers are only allowed on a replica set member or mongos");

        Assert.True(MongoBulkOperationExecutor.IsTransactionsUnsupported(exception));
    }

    [Fact]
    public static void Does_not_classify_an_unrelated_IllegalOperation()
    {
        // Code 20 is IllegalOperation generally. An unrelated illegal operation inside a transaction
        // must NOT be relabelled as "your deployment does not support transactions".
        var exception = CommandException(
            20, "Stage not supported inside of a multi-document transaction: $unionWith");

        Assert.False(MongoBulkOperationExecutor.IsTransactionsUnsupported(exception));
    }

    [Fact]
    public static void Does_not_classify_an_unrelated_exception()
        => Assert.False(
            MongoBulkOperationExecutor.IsTransactionsUnsupported(
                new InvalidOperationException("something else entirely")));

    // The two tests below pin the *conjunctions*, which nothing else covered. Each arm of
    // IsTransactionsUnsupported is `type && message`, and until now only the message half was ever varied --
    // so widening either arm's type half (say to `exception is Exception`, or by dropping the type test when
    // refactoring) passed the whole existing suite. The type half is exactly what the safety argument at the
    // body-side re-map in RunInBulkTransaction rests on: it is only safe to reclassify a body failure as
    // "your deployment does not support transactions" because every canonical bulk translation failure is an
    // InvalidOperationException and neither arm matches that type. Arm 2 was dead at one point during this
    // work and was restored without a test; these are the tests that would have caught both.

    [Fact]
    public static void Does_not_classify_the_transaction_numbers_message_on_a_non_Mongo_exception()
    {
        // Arm 1 requires MongoException. An InvalidOperationException is the type every canonical bulk
        // translation failure uses, so matching this message on it would let a translation failure be
        // relabelled as a deployment capability problem.
        var exception = new InvalidOperationException(
            "Transaction numbers are only allowed on a replica set member or mongos");

        Assert.False(MongoBulkOperationExecutor.IsTransactionsUnsupported(exception));
        Assert.Null(MongoBulkOperationExecutor.MapBulkTransactionFailure(exception));
    }

    [Fact]
    public static void Does_not_classify_the_does_not_support_transactions_message_on_a_MongoException()
    {
        // Arm 2 requires NotSupportedException -- specifically the one the provider's own MongoTransaction.Start
        // raises. A driver MongoException carrying the same words is a different failure and must not be
        // rewritten.
        var exception = new MongoException("This deployment does not support transactions right now");

        Assert.False(MongoBulkOperationExecutor.IsTransactionsUnsupported(exception));
        Assert.Null(MongoBulkOperationExecutor.MapBulkTransactionFailure(exception));
    }

    // MapBulkTransactionFailure is what the four transaction sites in MongoBulkOperationExecutor actually call;
    // the tests below pin the mapping itself, not just the predicate it delegates to -- that the mapped error is
    // the actionable "replica set or sharded cluster is required" one, that the original failure survives as
    // InnerException for diagnosis, and that an unmatched failure yields null so the caller's bare `throw;`
    // preserves the original stack trace.

    [Fact]
    public static void Maps_a_classified_failure_to_the_actionable_standalone_error()
    {
        var original = new NotSupportedException("The current MongoDB deployment does not support transactions.");

        var mapped = MongoBulkOperationExecutor.MapBulkTransactionFailure(original);

        Assert.NotNull(mapped);
        Assert.Contains("does not support multi-document transactions", mapped.Message);
        Assert.Contains("replica set or sharded cluster is required", mapped.Message);
        Assert.Same(original, mapped.InnerException);
    }

    [Fact]
    public static void Maps_the_transaction_numbers_MongoException_to_the_actionable_standalone_error()
    {
        var original = new MongoException("Transaction numbers are only allowed on a replica set member or mongos");

        var mapped = MongoBulkOperationExecutor.MapBulkTransactionFailure(original);

        Assert.NotNull(mapped);
        Assert.Contains("does not support multi-document transactions", mapped.Message);
        Assert.Same(original, mapped.InnerException);
    }

    [Fact]
    public static void Leaves_an_unrelated_failure_unmapped()
        => Assert.Null(
            MongoBulkOperationExecutor.MapBulkTransactionFailure(
                new InvalidOperationException("something else entirely")));
}

#endif
