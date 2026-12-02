using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.Logging;
using YAF.Application.Context;
using YAF.Application.Pipeline;

namespace YAF.Application.Security;

/// <summary>
/// The recorder of a host without <c>AddYafInfrastructure</c>: fills the event, writes one log record in category <c>YAF.Security</c> (event
/// ids 4001–4003 by severity) and counts it on <c>yaf.security.events</c> of meter <c>YAF.Application</c>. It calls no sink.
/// </summary>
/// <remarks>
/// The log record carries the type, the outcome, the event's id and the reason, never a value. Tenant, actor, initiator, origin, correlation
/// id and trace id stay on the event; they reach the log through the entry point's scope (plan 0018, Q10). Both factories are required and
/// have no fallback, so that logging and metrics are never switched off unnoticed (plan 0018, decision log 2026-12-02). Without an execution
/// context, or without an accessor, it records what the event carries.
/// </remarks>
internal sealed partial class DefaultSecurityEventRecorder : ISecurityEventRecorder
{
    private readonly ILogger _logger;
    private readonly Meter _meter;
    private readonly Counter<long> _events;
    private readonly TimeProvider _timeProvider;
    private readonly IExecutionContextAccessor? _accessor;

    public DefaultSecurityEventRecorder(
        ILoggerFactory loggerFactory, IMeterFactory meterFactory, TimeProvider timeProvider, IEnumerable<IExecutionContextAccessor> accessors)
    {
        _logger = loggerFactory.CreateLogger("YAF.Security");
        _meter = TelemetryMiddleware.CreateMeter(meterFactory);
        _events = _meter.CreateCounter<long>("yaf.security.events", description: "Security events by type and severity.");
        _timeProvider = timeProvider;
        _accessor = accessors.LastOrDefault();
    }

    public void Record(SecurityEvent securityEvent)
    {
        ArgumentNullException.ThrowIfNull(securityEvent);
        var e = Complete(securityEvent);
        switch (e.Severity)
        {
            case SecurityEventSeverity.Information:
                Log.SecurityEventInformation(_logger, e.Type, e.Outcome, e.Id, e.Reason);
                break;
            case SecurityEventSeverity.Warning:
                Log.SecurityEventWarning(_logger, e.Type, e.Outcome, e.Id, e.Reason);
                break;
            default:
                Log.SecurityEventCritical(_logger, e.Type, e.Outcome, e.Id, e.Reason);
                break;
        }

        var severity = e.Severity switch
        {
            SecurityEventSeverity.Information => "information",
            SecurityEventSeverity.Warning => "warning",
            _ => "critical",
        };
        _events.Add(1, new("type", e.Type), new("severity", severity));
    }

    /// <summary>Fills the id, the time and the members of the current execution context that the event leaves empty.</summary>
    internal SecurityEvent Complete(SecurityEvent e)
    {
        var context = CurrentContext();
        var now = _timeProvider.GetUtcNow();
        return e with
        {
            Id = e.Id == Guid.Empty ? Guid.CreateVersion7(now) : e.Id,
            Time = e.Time == default ? now : e.Time,
            Tenant = e.Tenant ?? context?.TenantId,
            Actor = e.Actor ?? context?.Actor,
            Initiator = e.Initiator ?? context?.Initiator,
            Origin = e.Origin ?? context?.Origin,
            CorrelationId = e.CorrelationId ?? context?.CorrelationId,
            TraceId = e.TraceId
                ?? (Activity.Current is { IdFormat: ActivityIdFormat.W3C } activity ? activity.TraceId.ToHexString() : null)
                ?? (context?.TraceParent is { Length: >= 35 } parent ? parent[3..35] : null),
        };
    }

    private IExecutionContext? CurrentContext()
    {
        try
        {
            return _accessor?.Current;
        }
        catch (MissingExecutionContextException)
        {
            return null;
        }
    }

    private static partial class Log
    {
        private const string Template = "Security event {SecurityEventType} {Outcome} {SecurityEventId}: reason {Reason}";

        [LoggerMessage(EventId = 4001, Level = LogLevel.Information, Message = Template)]
        public static partial void SecurityEventInformation(
            ILogger logger, string securityEventType, SecurityEventOutcome outcome, Guid securityEventId, string? reason);

        [LoggerMessage(EventId = 4002, Level = LogLevel.Warning, Message = Template)]
        public static partial void SecurityEventWarning(
            ILogger logger, string securityEventType, SecurityEventOutcome outcome, Guid securityEventId, string? reason);

        [LoggerMessage(EventId = 4003, Level = LogLevel.Critical, Message = Template)]
        public static partial void SecurityEventCritical(
            ILogger logger, string securityEventType, SecurityEventOutcome outcome, Guid securityEventId, string? reason);
    }
}
