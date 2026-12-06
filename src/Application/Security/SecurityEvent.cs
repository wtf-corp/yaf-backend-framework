using YAF.Application.Context;
using YAF.Application.Telemetry;
using YAF.Core.Ids;

namespace YAF.Application.Security;

/// <summary>
/// A security-relevant fact (<c>09</c> §8). The caller sets the type, severity, outcome, resource and reason; the recorder fills the id, the
/// time and, from the current execution context, the members the caller left empty.
/// </summary>
/// <example>
/// <code language="csharp">
/// recorder.Record(new SecurityEvent
/// {
///     Type = SecurityEventTypes.AuthzDenied,
///     Severity = SecurityEventSeverity.Warning,
///     Outcome = SecurityEventOutcome.Denied,
///     Reason = "core.authorization.forbidden",
/// });
/// </code>
/// </example>
public sealed record SecurityEvent
{
    /// <summary>Gets the event's id, a UUIDv7; the recorder sets it when it is empty.</summary>
    public Guid Id { get; init; }

    /// <summary>Gets when the event happened, in UTC from <see cref="TimeProvider"/>; the recorder sets it when it is the default.</summary>
    public DateTimeOffset Time { get; init; }

    /// <summary>Gets the event type, one of <see cref="SecurityEventTypes"/>.</summary>
    public required string Type { get; init; }

    /// <summary>Gets how serious the event is.</summary>
    public SecurityEventSeverity Severity { get; init; }

    /// <summary>Gets what became of the operation.</summary>
    public SecurityEventOutcome Outcome { get; init; }

    /// <summary>Gets the tenant the operation was for, if any.</summary>
    public TenantId? Tenant { get; init; }

    /// <summary>Gets the principal that acted, if one was known.</summary>
    public Principal? Actor { get; init; }

    /// <summary>Gets the user who started the operation, for asynchronous work.</summary>
    public PrincipalRef? Initiator { get; init; }

    /// <summary>Gets the entry point the operation came through, such as <c>http</c> or <c>job</c>.</summary>
    public string? Origin { get; init; }

    /// <summary>Gets the id that relates the logs and traces of the flow of work.</summary>
    public CorrelationId? CorrelationId { get; init; }

    /// <summary>Gets the W3C trace id of the operation.</summary>
    public string? TraceId { get; init; }

    /// <summary>Gets the name of what the operation was aimed at, such as a request type; never a value.</summary>
    public string? Resource { get; init; }

    /// <summary>Gets why the event happened, such as an error code or an elevation's reason; never a value.</summary>
    public string? Reason { get; init; }

    /// <summary>
    /// Gets the event's classified data, such as the subject of a data export. It is never logged. A recorder with an
    /// <see cref="IRedactingFormatter"/> hands it to the sinks as the formatter's redacted text; one without drops it (<c>11</c> §3).
    /// </summary>
    public object? Data { get; init; }
}
