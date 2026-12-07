using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using YAF.Application.Context;
using YAF.Application.Security;
using YAF.Application.Telemetry;

namespace YAF.Persistence.EfCore.Events;

/// <summary>
/// The sink that stores security events (<c>05</c> §8, <c>09</c> §8; plan 0023, Q4): queues each completed event for the
/// <see cref="SecurityEventWriterService{TContext}"/>, which inserts it in a transaction of its own, so that the event of a refused or
/// rolled-back save is kept. A singleton that takes no scoped service.
/// </summary>
/// <remarks>
/// The queue holds at most <see cref="Capacity"/> events per instance. An event that finds it full is dropped with log event 2010
/// (<c>SecurityEventStoreFailed</c>); the log, the metric and the other sinks have had it already.
/// </remarks>
internal sealed partial class SecurityEventStore(ILogger<SecurityEventStore> logger) : ISecurityEventSink
{
    public const int Capacity = 10_000;

    private readonly Channel<SecurityEvent> _queue =
        Channel.CreateBounded<SecurityEvent>(new BoundedChannelOptions(Capacity) { SingleReader = true });

    // The queued events, for the writer.
    public ChannelReader<SecurityEvent> Reader => _queue.Reader;

    public void Write(SecurityEvent securityEvent)
    {
        ArgumentNullException.ThrowIfNull(securityEvent);
        if (!_queue.Writer.TryWrite(securityEvent))
        {
            Log.NotStored(logger, LogLevel.Error, $"the queue holds {Capacity} events already, so {securityEvent.Type} {securityEvent.Id} was dropped");
        }
    }

    // The row of a completed event: severity and outcome by name, principals written <kind>:<id>, the data as the recorder redacted it.
    public static SecurityEventRow Row(SecurityEvent e) => new()
    {
        Id = e.Id,
        OccurredAt = e.Time,
        Type = e.Type,
        Severity = e.Severity.ToString(),
        Tenant = e.Tenant?.Value,
        Actor = e.Actor is { } actor ? Name(actor.Kind, actor.UserId?.Value.ToString() ?? actor.Name) : null,
        Initiator = e.Initiator is { } initiator ? Name(initiator.Kind, initiator.Id.Value.ToString()) : null,
        Origin = e.Origin,
        CorrelationId = e.CorrelationId?.Value,
        TraceId = e.TraceId,
        Outcome = e.Outcome.ToString(),
        Resource = e.Resource,
        Reason = e.Reason,
        Data = e.Data as string,
    };

    // A principal written <kind>:<id>, as on a business event: a user's id, a service's name or the system principal's reason.
    private static string Name(PrincipalKind kind, string? id)
    {
        var name = kind switch
        {
            PrincipalKind.User => "user",
            PrincipalKind.Service => "service",
            PrincipalKind.System => "system",
            _ => "anonymous",
        };
        return id is null ? name : $"{name}:{id}";
    }

    // Log event 2010, of the store and of its writer: why security events are not stored, never a value.
    internal static partial class Log
    {
        [LoggerMessage(EventId = TelemetryCatalog.SecurityEventStoreFailed, EventName = nameof(TelemetryCatalog.SecurityEventStoreFailed), Message = "Security events are not stored: {Reason}")]
        public static partial void NotStored(ILogger logger, LogLevel level, string reason);
    }
}
