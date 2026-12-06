using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.Logging;
using YAF.Application.Context;
using YAF.Application.Telemetry;

namespace YAF.Application.Security;

/// <summary>
/// The step every security event recorder shares: completes an event, writes its one log record (event ids 4001–4003 by severity) and counts
/// it. It is the building block of a recorder of your own, or of a package's, that must log and count events the way the default one does.
/// </summary>
/// <remarks>
/// The log record carries the type, the outcome, the event's id and the reason, never a value. Tenant, actor, initiator, origin, correlation
/// id and trace id stay on the event; they reach the log through the entry point's scope. The event's data is never logged: the writer
/// replaces it with its formatter's redacted text, or drops it without a formatter or when the formatter throws. The writer calls no sink: a recorder hands the event
/// <see cref="Write"/> returns to its sinks itself.
/// </remarks>
public sealed partial class SecurityEventWriter
{
    private readonly ILogger _logger;
    private readonly Counter<long> _events;
    private readonly TimeProvider _timeProvider;
    private readonly IExecutionContextAccessor? _accessor;
    private readonly IRedactingFormatter? _formatter;

    /// <summary>Creates a writer that logs to <paramref name="logger"/> and counts on <paramref name="events"/>.</summary>
    /// <param name="logger">The logger of the records, by convention of category <c>YAF.Security</c>.</param>
    /// <param name="events">The counter <c>yaf.security.events</c> of the calling package's meter; each event adds one, tagged with its type and severity.</param>
    /// <param name="timeProvider">The clock that fills an empty time and seeds an empty id.</param>
    /// <param name="accessor">The accessor of the current execution context, or <see langword="null"/> to record only what the event carries.</param>
    /// <param name="formatter">Redacts the event's data for the sinks, or <see langword="null"/> to drop the data.</param>
    /// <exception cref="ArgumentNullException"><paramref name="logger"/>, <paramref name="events"/> or <paramref name="timeProvider"/> is <see langword="null"/>.</exception>
    public SecurityEventWriter(
        ILogger logger, Counter<long> events, TimeProvider timeProvider, IExecutionContextAccessor? accessor, IRedactingFormatter? formatter = null)
    {
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(timeProvider);
        _logger = logger;
        _events = events;
        _timeProvider = timeProvider;
        _accessor = accessor;
        _formatter = formatter;
    }

    /// <summary>Completes <paramref name="securityEvent"/>, writes its log record, counts it and returns the completed event.</summary>
    /// <param name="securityEvent">The event. What the caller set is kept; an empty id, time or context member is filled.</param>
    /// <returns>
    /// The completed event: a version 7 id and the current time where they were empty, and tenant, actor, initiator, origin, correlation id
    /// and trace id from the current execution context and activity where the event left them empty. Without an execution context, the event
    /// keeps those members as it carries them. Its data is the formatter's redacted text, or <see langword="null"/> without a formatter or when the formatter throws.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="securityEvent"/> is <see langword="null"/>.</exception>
    public SecurityEvent Write(SecurityEvent securityEvent)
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
        return e;
    }

    private SecurityEvent Complete(SecurityEvent e)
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
            Data = Redact(e.Data),
        };
    }

    // A formatter that throws costs the event its data, not the event: it is recorded as without a formatter. The exception is not logged,
    // because its message may hold the value (12 §2 rule 3).
    private string? Redact(object? data)
    {
        if (data is null || _formatter is null)
        {
            return null;
        }

        try
        {
            return _formatter.Format(data);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return null;
        }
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

        [LoggerMessage(EventId = TelemetryCatalog.SecurityEventInformation, Level = LogLevel.Information, Message = Template)]
        public static partial void SecurityEventInformation(
            ILogger logger, string securityEventType, SecurityEventOutcome outcome, Guid securityEventId, string? reason);

        [LoggerMessage(EventId = TelemetryCatalog.SecurityEventWarning, Level = LogLevel.Warning, Message = Template)]
        public static partial void SecurityEventWarning(
            ILogger logger, string securityEventType, SecurityEventOutcome outcome, Guid securityEventId, string? reason);

        [LoggerMessage(EventId = TelemetryCatalog.SecurityEventCritical, Level = LogLevel.Critical, Message = Template)]
        public static partial void SecurityEventCritical(
            ILogger logger, string securityEventType, SecurityEventOutcome outcome, Guid securityEventId, string? reason);
    }
}
