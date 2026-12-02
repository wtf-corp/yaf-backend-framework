using System.Diagnostics.Metrics;
using Application.Tests.Pipeline;
using Microsoft.Extensions.Logging;

namespace Application.Tests.Security;

/// <summary>
/// The test's view of a host: a logger provider that keeps every record of category <c>YAF.Security</c> and a meter listener that keeps the
/// <c>yaf.security.events</c> measurements of the given meter factory's meters only, so that tests running in parallel do not see each other's.
/// </summary>
internal sealed class SecurityEventCapture : ILoggerProvider
{
    private readonly MeterListener _listener = new();

    public List<LogRecord> Logs { get; } = [];

    public List<(long Value, KeyValuePair<string, object?>[] Tags)> Counts { get; } = [];

    public void Listen(IMeterFactory factory)
    {
        _listener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Scope == factory && instrument.Meter.Name == "YAF.Application" && instrument.Name == "yaf.security.events")
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        _listener.SetMeasurementEventCallback<long>((_, value, tags, _) => Counts.Add((value, tags.ToArray())));
        _listener.Start();
    }

    public ILogger CreateLogger(string categoryName) => categoryName == "YAF.Security" ? new Logger(Logs) : new Logger([]);

    public void Dispose() => _listener.Dispose();

    private sealed class Logger(List<LogRecord> records) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            records.Add(new LogRecord(logLevel, eventId, formatter(state, exception), [.. state as IReadOnlyList<KeyValuePair<string, object?>> ?? []]));
    }
}
