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
using System.Diagnostics;

namespace MongoDB.EntityFrameworkCore.FunctionalTests.Utilities;

/// <summary>
/// Captures every <c>EventData</c> payload dispatched to <see cref="DiagnosticSource"/> subscribers, for tests
/// that need to assert on the payload itself rather than (or in addition to) the <c>ILogger</c>-rendered message.
/// Subscribes broadly to every <see cref="DiagnosticListener"/> in the process — including ones that already
/// exist at subscribe time — so it doesn't need to know EF Core's diagnostic source name; callers filter
/// <see cref="Payloads"/> by the payload type(s) they care about.
/// </summary>
/// <remarks>
/// Listeners are process-wide and FunctionalTests runs test collections in parallel, so only payloads written on the async flow that
/// created the spy are recorded, and the spy only reports itself as enabled on that flow. <see cref="DiagnosticListener"/> checks and
/// writes synchronously on the caller's flow, so that is exactly the events raised by the creating test's own operations.
/// </remarks>
internal sealed class DiagnosticSourceSpy : IObserver<DiagnosticListener>, IObserver<KeyValuePair<string, object?>>, IDisposable
{
    private static readonly AsyncLocal<DiagnosticSourceSpy?> CurrentSpy = new();

    private readonly ConcurrentBag<IDisposable> _subscriptions = [];

    public readonly ConcurrentBag<object> Payloads = [];

    private DiagnosticSourceSpy()
    {
    }

    public static DiagnosticSourceSpy Create()
    {
        var spy = new DiagnosticSourceSpy();
        // Set in this synchronous method, so the value stays in the caller's execution context and flows into its awaits.
        CurrentSpy.Value = spy;
        spy._subscriptions.Add(DiagnosticListener.AllListeners.Subscribe(spy));
        return spy;
    }

    // The predicate keeps IsEnabled flow-scoped too: without it, a live spy would tell every concurrent test that a
    // DiagnosticSource subscriber is attached, defeating code that skips work when nobody is listening.
    void IObserver<DiagnosticListener>.OnNext(DiagnosticListener listener)
        => _subscriptions.Add(listener.Subscribe(this, (_, _, _) => ReferenceEquals(CurrentSpy.Value, this)));

    void IObserver<KeyValuePair<string, object?>>.OnNext(KeyValuePair<string, object?> value)
    {
        if (value.Value != null && ReferenceEquals(CurrentSpy.Value, this))
        {
            Payloads.Add(value.Value);
        }
    }

    void IObserver<DiagnosticListener>.OnError(Exception error)
    {
    }

    void IObserver<KeyValuePair<string, object?>>.OnError(Exception error)
    {
    }

    void IObserver<DiagnosticListener>.OnCompleted()
    {
    }

    void IObserver<KeyValuePair<string, object?>>.OnCompleted()
    {
    }

    public void Dispose()
    {
        if (ReferenceEquals(CurrentSpy.Value, this))
        {
            CurrentSpy.Value = null;
        }

        foreach (var subscription in _subscriptions)
        {
            subscription.Dispose();
        }
    }
}
