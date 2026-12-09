using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace CretFlow.Api.Tests;

internal sealed record CapturedLog(string Category, LogLevel Level, string Message, Exception? Exception);

// Records what reaches the logging providers, after the application's own level filters.
internal sealed class LogCapture : ILoggerProvider
{
    private readonly ConcurrentQueue<CapturedLog> _entries = new();

    public IReadOnlyList<CapturedLog> Entries => [.. _entries];

    public ILogger CreateLogger(string categoryName) => new CapturingLogger(categoryName, _entries);

    public void Dispose()
    {
    }

    private sealed class CapturingLogger(string category, ConcurrentQueue<CapturedLog> entries) : ILogger
    {
        private readonly string _category = category;
        private readonly ConcurrentQueue<CapturedLog> _entries = entries;

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            _entries.Enqueue(new CapturedLog(_category, logLevel, formatter(state, exception), exception));
    }
}
