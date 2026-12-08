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
/// Allows MongoDB-specific configuration to be performed on <see cref="DbContextOptions"/>.
/// </summary>
public class MongoDbContextOptionsBuilder : IMongoDbContextOptionsBuilderInfrastructure
{
    /// <summary>
    /// Creates a <see cref="MongoDbContextOptionsBuilder" /> with the required options builder.
    /// </summary>
    /// <param name="optionsBuilder">The <see cref="DbContextOptionsBuilder"/> to start from.</param>
    public MongoDbContextOptionsBuilder(DbContextOptionsBuilder optionsBuilder)
    {
        OptionsBuilder = optionsBuilder;
    }

    /// <summary>
    /// Clones the configuration in this builder.
    /// </summary>
    /// <returns>The cloned configuration.</returns>
    protected virtual DbContextOptionsBuilder OptionsBuilder { get; }

    DbContextOptionsBuilder IMongoDbContextOptionsBuilderInfrastructure.OptionsBuilder => OptionsBuilder;

    /// <summary>
    /// Allows <see cref="DateTime"/> values with <see cref="DateTimeKind.Unspecified"/> or <see cref="DateTimeKind.Local"/> to be
    /// stored, converting them to UTC through the host's local time zone as earlier versions did. By default such values
    /// throw <see cref="InvalidOperationException"/>, because the stored instant would depend on the time zone of the machine
    /// running the application.
    /// </summary>
    /// <param name="allow"><see langword="true"/> to allow them (the default when called); <see langword="false"/> to reject them.</param>
    /// <returns>The same builder so that multiple calls can be chained.</returns>
    public virtual MongoDbContextOptionsBuilder AllowNonUtcDateTimes(bool allow = true)
    {
        var extension = (OptionsBuilder.Options.FindExtension<MongoOptionsExtension>() ?? new MongoOptionsExtension())
            .WithAllowNonUtcDateTimes(allow);

        ((IDbContextOptionsBuilderInfrastructure)OptionsBuilder).AddOrUpdateExtension(extension);
        return this;
    }
}
