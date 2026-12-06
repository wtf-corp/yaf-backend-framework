using System.Diagnostics.Metrics;
using Microsoft.Extensions.Logging;
using YAF.Application.Context;
using YAF.Application.Pipeline;
using YAF.Application.Telemetry;

namespace YAF.Application.Security;

/// <summary>
/// The recorder of a host without <c>AddYafInfrastructure</c>: fills the event, writes one log record in category <c>YAF.Security</c> (event
/// ids 4001–4003 by severity) and counts it on <c>yaf.security.events</c> of meter <c>YAF.Application</c>. It calls no sink.
/// </summary>
/// <remarks>
/// The log record carries the type, the outcome, the event's id and the reason, never a value. Tenant, actor, initiator, origin, correlation
/// id and trace id stay on the event; they reach the log through the entry point's scope (plan 0018, Q10). Both factories are required and
/// have no fallback, so that logging and metrics are never switched off unnoticed (plan 0018, decision log 2026-12-02). Without an execution
/// context, or without an accessor, it records what the event carries. It passes no formatter, so the event's data is dropped: it has no
/// sink to receive it.
/// </remarks>
internal sealed class DefaultSecurityEventRecorder : ISecurityEventRecorder
{
    private readonly Meter _meter;

    public DefaultSecurityEventRecorder(
        ILoggerFactory loggerFactory, IMeterFactory meterFactory, TimeProvider timeProvider, IEnumerable<IExecutionContextAccessor> accessors)
    {
        _meter = TelemetryMiddleware.CreateMeter(meterFactory);
        Writer = new SecurityEventWriter(
            loggerFactory.CreateLogger(TelemetryCatalog.Security),
            _meter.CreateCounter<long>(TelemetryCatalog.SecurityEventsMetric, description: "Security events by type and severity."),
            timeProvider,
            accessors.LastOrDefault());
    }

    /// <summary>The writing step this recorder hands each event to.</summary>
    internal SecurityEventWriter Writer { get; }

    public void Record(SecurityEvent securityEvent) => Writer.Write(securityEvent);
}
