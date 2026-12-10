using YAF.Application.Context;
using YAF.Application.Messaging;
using YAF.Core.Ids;
using YAF.Core.Messaging;
using YAF.Infrastructure.Messaging.Envelopes;

namespace YAF.Infrastructure.Messaging.Outbox;

// Publishes an integration event by adding its row to the outbox of the scope's unit of work (06 §3): the envelope is built from the execution
// context and written whole, its data protected when the event type is classified (T17), and the store throws outside a unit of work. One
// per scope, so that the ids it gives sort in publish order: Guid.CreateVersion7 orders by the millisecond only, so each id takes a
// millisecond after the one before (research §4).
internal sealed class OutboxPublisher(
    IOutboxStore store, IExecutionContextAccessor accessor, EnvelopeFactory envelopes, EnvelopeSerializer serializer, PayloadProtection protection,
    TimeProvider time)
    : IIntegrationEventPublisher
{
    private DateTimeOffset _lastIdTime = DateTimeOffset.MinValue;

    public void Publish<T>(T integrationEvent, PublishOptions? options = null)
        where T : IIntegrationEvent
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var context = accessor.Current;
        var id = NextId();
        var envelope = envelopes.Create(integrationEvent, id, context, options?.PartitionKey);
        var stored = protection.Stored(id, envelope.TenantId, envelope.Type, serializer.Write(envelope));
        store.Add(new OutboxMessage(id, envelope.TenantId, envelope.Type, stored, envelope.Time)
        {
            PartitionKey = options?.PartitionKey,
            DeduplicationId = options?.DeduplicationId,
            NotBefore = options?.NotBefore ?? envelope.Time,
        });
    }

    private MessageId NextId()
    {
        var now = time.GetUtcNow();
        now = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMillisecond));
        _lastIdTime = now > _lastIdTime ? now : _lastIdTime.AddMilliseconds(1);
        return MessageId.From(Guid.CreateVersion7(_lastIdTime));
    }
}
