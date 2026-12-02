using System.Diagnostics.Metrics;
using Microsoft.Extensions.Logging;

namespace Infrastructure.Tests.Security;

/// <summary>
/// The logger and meter factories a recorder is built with, which keep every log record and the <c>yaf.security.events</c> measurements of
/// meter <c>YAF.Infrastructure</c> made through them only, so that tests running in parallel do not see each other's. The test project has
/// no logging or metrics implementation, so the factories are written here.
/// </summary>
internal sealed class SecurityEventCapture : ILoggerFactory, IMeterFactory
{
    private readonly MeterListener _listener = new();
    private readonly List<Meter> _meters = [];

    public SecurityEventCapture()
    {
        _listener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Scope == this && instrument.Meter.Name == "YAF.Infrastructure" && instrument.Name == "yaf.security.events")
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        _listener.SetMeasurementEventCallback<long>((_, value, tags, _) => Counts.Add((value, tags.ToArray())));
        _listener.Start();
    }

    public List<LogRecord> Logs { get; } = [];

    public List<(long Value, KeyValuePair<string, object?>[] Tags)> Counts { get; } = [];

    public ILogger CreateLogger(string categoryName) => new Logger(categoryName, Logs);

    public Meter Create(MeterOptions options)
    {
        options.Scope = this;
        var meter = new Meter(options);
        _meters.Add(meter);
        return meter;
    }

    public void AddProvider(ILoggerProvider provider) => throw new NotSupportedException();

    public void Dispose()
    {
        _listener.Dispose();
        _meters.ForEach(meter => meter.Dispose());
    }

    private sealed class Logger(string category, List<LogRecord> records) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            records.Add(new LogRecord(
                category, logLevel, eventId, formatter(state, exception), [.. state as IReadOnlyList<KeyValuePair<string, object?>> ?? []], exception));
    }

    internal sealed record LogRecord(
        string Category, LogLevel Level, EventId Id, string Message, IReadOnlyList<KeyValuePair<string, object?>> State, Exception? Exception);
}
