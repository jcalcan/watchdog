using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace Watchdog.Tests.Support;

/// <summary>
/// An in-memory <see cref="ILoggerProvider"/> that records every formatted log
/// message across all categories, so tests can assert that specific SAFE
/// diagnostic lines were emitted (e.g. webhook receipt categories) without any
/// real logging sink. Thread-safe for the test host's request pipeline.
/// </summary>
public sealed class CapturingLoggerProvider : ILoggerProvider
{
    public ConcurrentQueue<string> Messages { get; } = new();

    public ILogger CreateLogger(string categoryName) => new CapturingLogger(Messages);

    public void Dispose() { }

    /// <summary>True when any captured message contains <paramref name="fragment"/>.</summary>
    public bool Contains(string fragment) => Messages.Any(m => m.Contains(fragment, StringComparison.Ordinal));

    /// <summary>All captured messages joined, for diagnostics on a failing assert.</summary>
    public string All() => string.Join("\n", Messages);

    private sealed class CapturingLogger : ILogger
    {
        private readonly ConcurrentQueue<string> _messages;
        public CapturingLogger(ConcurrentQueue<string> messages) => _messages = messages;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            _messages.Enqueue(formatter(state, exception));
        }
    }
}
