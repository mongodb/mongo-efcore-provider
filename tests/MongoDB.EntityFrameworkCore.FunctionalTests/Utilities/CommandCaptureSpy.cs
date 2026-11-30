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

using System.Collections.Concurrent;
using System.Collections.Generic;
using MongoDB.Driver;
using MongoDB.Driver.Core.Events;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Utilities;

/// <summary>
/// Captures the names of commands actually sent to the server, via the driver's own
/// <see cref="MongoClientSettings.ClusterConfigurator"/> event-subscriber hook. Some failure paths never put a
/// command on the wire at all (e.g. one whose already-cancelled token short-circuits before the write) -- that
/// distinction is invisible to EF Core's ILogger/DiagnosticSource layer, which only knows about the driver call
/// it made, not whether that call ever reached the server. Tests that need "was this command actually sent"
/// rather than "was this call attempted" must observe the wire directly, via this spy.
/// </summary>
internal sealed class CommandCaptureSpy
{
    private readonly ConcurrentBag<string> _commandNames = [];

    public IReadOnlyCollection<string> CommandNames => _commandNames;

    /// <summary>
    /// Appends this spy onto <paramref name="settings"/>'s <see cref="MongoClientSettings.ClusterConfigurator"/>,
    /// preserving any configurator already assigned there. Call before constructing the <see cref="MongoClient"/>
    /// that uses these settings.
    /// </summary>
    public static CommandCaptureSpy AttachTo(MongoClientSettings settings)
    {
        var spy = new CommandCaptureSpy();
        settings.ClusterConfigurator += builder => builder.Subscribe<CommandStartedEvent>(e => spy._commandNames.Add(e.CommandName));
        return spy;
    }
}
