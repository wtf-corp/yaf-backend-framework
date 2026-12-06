using System.Diagnostics.Metrics;
using Microsoft.Extensions.Logging;
using YAF.Application.Context;
using YAF.Application.Security;
using YAF.Application.Telemetry;

namespace YAF.Infrastructure.Security;

/// <summary>
/// The recorder of a host with <c>AddYafInfrastructure</c>: hands each event to the <see cref="SecurityEventWriter"/>, which completes, logs
/// (category <c>YAF.Security</c>) and counts it on meter <c>YAF.Infrastructure</c>, and then gives the completed event to every
/// <see cref="ISecurityEventSink"/> (<c>09</c> §8). The event's data reaches the sinks redacted by the host's
/// <see cref="IRedactingFormatter"/>, and is dropped in a host without one (<c>11</c> §3).
/// </summary>
/// <remarks>
/// A sink that throws is logged (event id 4004) and stops neither the other sinks nor the request. Both factories are required and have no
/// fallback (plan 0018, decision log 2026-12-02).
/// </remarks>
internal sealed partial class SecurityEventRecorder : ISecurityEventRecorder
{
    private static readonly string? s_version = typeof(SecurityEventRecorder).Assembly.GetName().Version?.ToString();

    private readonly ILogger _logger;
    private readonly Meter _meter;
    private readonly SecurityEventWriter _writer;
    private readonly ISecurityEventSink[] _sinks;

    public SecurityEventRecorder(
        ILoggerFactory loggerFactory,
        IMeterFactory meterFactory,
        TimeProvider timeProvider,
        IEnumerable<IExecutionContextAccessor> accessors,
        IEnumerable<ISecurityEventSink> sinks,
        IRedactingFormatter? formatter = null)
    {
        _logger = loggerFactory.CreateLogger(TelemetryCatalog.Security);
        _meter = meterFactory.Create(
            new MeterOptions(TelemetryCatalog.InfrastructureSource) { Version = s_version, TelemetrySchemaUrl = TelemetryCatalog.SchemaUrl });
        _writer = new SecurityEventWriter(
            _logger,
            _meter.CreateCounter<long>(TelemetryCatalog.SecurityEventsMetric, description: "Security events by type and severity."),
            timeProvider,
            accessors.LastOrDefault(),
            formatter);
        _sinks = [.. sinks];
    }

    public void Record(SecurityEvent securityEvent)
    {
        var e = _writer.Write(securityEvent);
        foreach (var sink in _sinks)
        {
            // A sink stops neither the other sinks nor the request (plan 0018, T19); its failure is logged once, here. Running out of memory
            // is not a sink's failure and is not caught.
            try
            {
                sink.Write(e);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                Log.SinkFailed(_logger, sink.GetType().ToString(), e.Id, exception);
            }
        }
    }

    private static partial class Log
    {
        [LoggerMessage(EventId = TelemetryCatalog.SinkFailed, EventName = nameof(TelemetryCatalog.SinkFailed), Level = LogLevel.Error, Message = "Security event sink {SinkType} failed on {SecurityEventId}")]
        public static partial void SinkFailed(ILogger logger, string sinkType, Guid securityEventId, Exception exception);
    }
}
