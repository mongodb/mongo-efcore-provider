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

// Server-free coverage for the slicing arithmetic behind phase 2's batched { _id: { $in: [...] } } filters.
// The end-to-end multi-batch behaviour is covered by
// ExecuteDeleteTests.ExecuteDelete_two_phase_splits_phase_2_across_batches_inside_one_transaction (and its
// ExecuteUpdateTests twin), which shrinks the ceiling to drive several batches against a real server; this file
// pins the arithmetic itself -- boundary counts, no id lost, no id duplicated -- which is a pure function and
// needs no server.

#if !EF8

using System.Linq;
using MongoDB.Bson;
using MongoDB.EntityFrameworkCore.Storage;

namespace MongoDB.EntityFrameworkCore.UnitTests.Storage;

public static class BulkIdBatchingTests
{
    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    [InlineData(2, 1)]
    [InlineData(3, 1)]
    [InlineData(4, 2)]
    [InlineData(6, 2)]
    [InlineData(7, 3)]
    public static void Splits_into_the_expected_number_of_batches(int idCount, int expectedBatches)
    {
        var ids = Enumerable.Range(0, idCount).Select(i => (BsonValue)i).ToList();

        var batches = MongoBulkOperationExecutor.BatchIds(ids, batchSize: 3).ToList();

        Assert.Equal(expectedBatches, batches.Count);

        // An empty batch would mean phase 2 sending a `{ _id: { $in: [] } }` command that can only ever match
        // nothing, and an over-full one would defeat the ceiling this exists to enforce.
        Assert.All(batches, batch => Assert.InRange(batch.Count, 1, 3));

        // The load-bearing assertion: concatenating the batches must reproduce the input exactly, in order. A
        // sum-of-counts check alone would pass for an off-by-one that dropped one id while duplicating another.
        Assert.Equal(ids, batches.SelectMany(batch => batch));
    }
}

#endif
