using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace Http.Tests;

/// <summary>Records every entry of every category at every level, so that a test sees each log a request writes.</summary>
internal sealed class RecordingLoggerProvider : ILoggerProvider
{
    private readonly ConcurrentQueue<LogEntry> _entries = new();

    public IReadOnlyList<LogEntry> Entries => [.. _entries];

    public ILogger CreateLogger(string categoryName) => new RecordingLogger(categoryName, _entries);

    public void Dispose()
    {
    }

    private sealed class RecordingLogger(string category, ConcurrentQueue<LogEntry> entries) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            // Copied here: the generated state of a log method is emptied once the call returns (ADR-0039).
            entries.Enqueue(new LogEntry(category, logLevel, eventId, exception, [.. state as IReadOnlyList<KeyValuePair<string, object?>> ?? []]));
    }
}

/// <summary>One recorded entry, with the named values of its message template.</summary>
internal sealed record LogEntry(
    string Category, LogLevel Level, EventId EventId, Exception? Exception, IReadOnlyList<KeyValuePair<string, object?>> Values)
{
    public object? this[string name] => Values.FirstOrDefault(value => value.Key == name).Value;
}
