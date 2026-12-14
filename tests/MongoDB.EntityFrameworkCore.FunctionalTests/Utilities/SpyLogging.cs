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
using System.Linq;
using Microsoft.Extensions.Logging;
using MongoDB.EntityFrameworkCore.Diagnostics;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Utilities;

internal class SpyLoggerProvider : ILoggerProvider
{
    public static (LoggerFactory, SpyLoggerProvider) Create()
    {
        var loggerFactory = new LoggerFactory();
        var spyLogger = new SpyLoggerProvider();
        loggerFactory.AddProvider(spyLogger);
        return (loggerFactory, spyLogger);
    }

    public readonly ConcurrentDictionary<string, SpyLogger> Loggers = [];

    public void Dispose()
    {
    }

    public ILogger CreateLogger(string categoryName)
        => Loggers.GetOrAdd(categoryName, _ => new SpyLogger());

    public string GetLogMessageByEventId(EventId eventId)
    {
        var key = eventId.Name![..eventId.Name!.LastIndexOf('.')];
        var logger = Assert.Single(Loggers, s => s.Key == key).Value;
        return Assert.Single(logger.Records, log => log.EventId == eventId && log.Exception == null).Message;
    }

    /// <summary>
    /// Asserts the executed MQL contains <paramref name="expected"/>, reporting the actual pipeline on failure.
    /// </summary>
    public void AssertExecutedMqlContains(string expected)
    {
        var actual = GetLogMessageByEventId(MongoEventId.ExecutedMqlQuery);
        Assert.True(actual.Contains(expected), $"Expected to find '{expected}' in:\n{actual}");
    }

    /// <summary>
    /// The one message of a bulk <c>ExecuteDelete</c>/<c>ExecuteUpdate</c> event for the given round trip (<c>Command</c>,
    /// <c>ReadTargets</c> or <c>WriteTargets</c>): a two-phase operation raises the event once for its read and once per batch written.
    /// </summary>
    public string GetBulkLogMessageByEventId(EventId eventId, string phase)
        => Assert.Single(GetLogMessagesByEventId(eventId), message => message.Contains($"Phase={phase},"));

    /// <summary>
    /// The one log record for the event, including a record that carries an exception.
    /// </summary>
    public SpyLogRecord GetLogRecordByEventId(EventId eventId)
    {
        var key = eventId.Name![..eventId.Name!.LastIndexOf('.')];
        var logger = Assert.Single(Loggers, s => s.Key == key).Value;
        return Assert.Single(logger.Records, log => log.EventId == eventId);
    }

    /// <summary>
    /// Every message logged for <paramref name="eventId"/>, in the order they were logged. Use this — not
    /// <see cref="GetLogMessageByEventId"/> — when the event can legitimately fire more than once for one
    /// operation (e.g. <c>ExecutingBulkDelete</c>, which fires once per phase-2 batch), and when the number of
    /// occurrences is itself what the test is pinning. <see cref="GetLogMessageByEventId"/> deliberately keeps
    /// its <c>Assert.Single</c> behaviour, so that tests expecting exactly one occurrence still fail loudly on
    /// an ambiguous match.
    /// </summary>
    public IReadOnlyList<string> GetLogMessagesByEventId(EventId eventId)
    {
        var key = eventId.Name![..eventId.Name!.LastIndexOf('.')];
        var logger = Assert.Single(Loggers, s => s.Key == key).Value;
        return logger.Records
            .Where(log => log.EventId == eventId && log.Exception == null)
            .Select(log => log.Message)
            .ToList();
    }
}

internal class SpyLogger : ILogger
{
    public readonly List<SpyLogRecord> Records = [];

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
        Func<TState, Exception?, string> formatter)
        => Records.Add(new SpyLogRecord(logLevel, eventId, formatter(state, exception), exception));

    public bool IsEnabled(LogLevel logLevel)
        => true;

    public IDisposable BeginScope<TState>(TState state) where TState : notnull
        => throw new NotImplementedException();
}

internal record SpyLogRecord(LogLevel LogLevel, EventId EventId, string Message, Exception? Exception);
