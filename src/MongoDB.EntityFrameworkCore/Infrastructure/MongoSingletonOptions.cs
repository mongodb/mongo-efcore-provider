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
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace MongoDB.EntityFrameworkCore.Infrastructure;

/// <summary>
/// Options that are read by singleton services, and so must be part of the internal service provider's cache key.
/// </summary>
internal interface IMongoSingletonOptions : ISingletonOptions
{
    /// <summary>
    /// <see langword="true"/> if non-Utc <see cref="DateTime"/> values are allowed to be written.
    /// </summary>
    bool AllowNonUtcDateTimes { get; }
}

/// <inheritdoc />
internal sealed class MongoSingletonOptions : IMongoSingletonOptions
{
    /// <inheritdoc />
    public bool AllowNonUtcDateTimes { get; private set; }

    /// <inheritdoc />
    public void Initialize(IDbContextOptions options)
        => AllowNonUtcDateTimes = options.FindExtension<MongoOptionsExtension>()?.AllowNonUtcDateTimes ?? false;

    /// <inheritdoc />
    public void Validate(IDbContextOptions options)
    {
        var allow = options.FindExtension<MongoOptionsExtension>()?.AllowNonUtcDateTimes ?? false;
        if (allow != AllowNonUtcDateTimes)
        {
            throw new InvalidOperationException(
                "A call to 'UseMongoDB' changed AllowNonUtcDateTimes, but the internal service provider is cached and shared, "
                + "so the change cannot take effect. Configure it the same way for every context that shares the service provider.");
        }
    }
}
