using System.Diagnostics;
using Microsoft.Extensions.Options;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Core.Messaging;

namespace YAF.Infrastructure.Messaging.Envelopes;

// Builds the envelope of an event published in the current operation: tenant, correlation and initiator from the execution context, the
// trace from the context and the current activity, the time from the host's clock in milliseconds (06 §5; 04 §7, last bullet).
internal sealed class EnvelopeFactory(IntegrationEventRegistry registry, IOptions<MessagingOptions> options, TimeProvider time)
{
    public Envelope Create(IIntegrationEvent integrationEvent, MessageId id, IExecutionContext context, string? partitionKey = null)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        ArgumentNullException.ThrowIfNull(context);
        var type = integrationEvent.GetType();
        var entry = registry.EventTypes.FirstOrDefault(entry => entry.Type == type)
            ?? throw new InvalidOperationException(
                $"Integration event type {type} is not registered: call PublishEventsFrom with its contracts assembly in AddYafMessaging.");
        var tenant = context.TenantId
            ?? throw new InvalidOperationException(
                $"Integration event {entry.WireName} cannot be published without a tenant: every message carries the tenant of the operation that published it (04 §7).");

        var now = time.GetUtcNow();
        var activity = Activity.Current;
        return new Envelope(id, $"urn:yaf:{options.Value.App}:{options.Value.Service}", entry.WireName,
            now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMillisecond)), tenant, context.CorrelationId, integrationEvent)
        {
            TraceParent = context.TraceParent ?? (activity is { IdFormat: ActivityIdFormat.W3C } ? activity.Id : null),
            TraceState = activity?.TraceStateString,

            // An operation a user started directly has the user as its actor and no initiator yet (04 §7, the table).
            Initiator = context.Initiator
                ?? (context.Actor is { Kind: PrincipalKind.User, UserId: { } user } ? new PrincipalRef(PrincipalKind.User, user) : null),
            PartitionKey = partitionKey,
        };
    }
}
