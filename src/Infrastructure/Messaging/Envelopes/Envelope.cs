using YAF.Application.Context;
using YAF.Core.Ids;

namespace YAF.Infrastructure.Messaging.Envelopes;

// One integration message as a CloudEvents 1.0 envelope (06 §5): the attributes CloudEvents defines, YAF's extensions and the event as data.
// The outbox stores it, the transports carry it and the consumer runtime builds its execution context from it (04 §7).
internal sealed record Envelope(MessageId Id, string Source, string Type, DateTimeOffset Time, TenantId TenantId, CorrelationId CorrelationId, object Data)
{
    public const string JsonContentType = "application/json";

    // A reader treats a missing datacontenttype as application/json (research §1).
    public string DataContentType { get; init; } = JsonContentType;

    public string? Subject { get; init; }

    public string? TraceParent { get; init; }

    public string? TraceState { get; init; }

    // The user who started the operation; absent when a system principal started it. A pseudonymous id of a person (06 §5).
    public PrincipalRef? Initiator { get; init; }

    public string? PartitionKey { get; init; }
}
