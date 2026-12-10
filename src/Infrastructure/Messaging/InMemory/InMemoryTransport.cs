using System.Globalization;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Core.Messaging;
using YAF.Infrastructure.Messaging.Consuming;
using YAF.Infrastructure.Messaging.Envelopes;
using YAF.Infrastructure.Messaging.Transports;

namespace YAF.Infrastructure.Messaging.InMemory;

// The in-memory transport (06 §6.1): a real implementation of the contract, isolated per instance, one per host under the key InMemory. The
// host publishes to its topic <app>.<service>.events. Valid for tests and single-service runs. The internal members below the contract are
// the test hooks YAF.Testing.Integration offers as factory.Messaging (owner's answer to Q10).
internal sealed class InMemoryTransport(IntegrationEventRegistry registry, IOptions<MessagingOptions> options, TimeProvider time) : IMessageTransport
{
    public const string Key = "InMemory";

    private readonly EnvelopeSerializer _serializer = new(registry);
    private readonly Lock _gate = new();
    private readonly Dictionary<string, InMemoryTopic> _topics = new(StringComparer.Ordinal);
    private readonly List<InMemorySubscription> _subscriptions = [];
    private readonly List<OutgoingMessage> _published = [];
    private readonly List<(DeadLetteredMessage Letter, OutgoingMessage Message)> _deadLetters = [];
    private int _inFlight;
    private TaskCompletionSource _idle = Idle();

    public string Name => "inmemory";

    public TransportCapabilities Capabilities => TransportCapabilities.Batching | TransportCapabilities.DeadLetter;

    // What the host published, in order.
    internal IReadOnlyList<OutgoingMessage> Published
    {
        get
        {
            lock (_gate)
            {
                return [.. _published];
            }
        }
    }

    internal IReadOnlyList<DeadLetteredMessage> DeadLetters
    {
        get
        {
            lock (_gate)
            {
                return [.. _deadLetters.Select(entry => entry.Letter)];
            }
        }
    }

    private string Topic => $"{options.Value.App}.{options.Value.Service}.events";

    public ValueTask PublishAsync(OutgoingMessage message, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(message);
        ct.ThrowIfCancellationRequested();
        lock (_gate)
        {
            var topic = _topics.GetValueOrDefault(Topic)
                ?? throw new InvalidOperationException($"Topic {Topic} does not exist: provision it (Messaging:Topology) before publishing.");
            _published.Add(message);
            Route(message, topic.Takers(message, _subscriptions));
        }

        return ValueTask.CompletedTask;
    }

    public async ValueTask PublishBatchAsync(IReadOnlyList<OutgoingMessage> messages, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(messages);
        foreach (var message in messages)
        {
            await PublishAsync(message, ct).ConfigureAwait(false);
        }
    }

    public IAsyncDisposable Subscribe(SubscriptionSpec spec, MessageHandler onMessage)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(onMessage);
        var subscription = new InMemorySubscription(this, spec, onMessage, options.Value.InMemory.MaxDeliveries);
        lock (_gate)
        {
            _subscriptions.Add(subscription);
        }

        return subscription;
    }

    // The host needs its own topic and the topics its subscriptions are bound to; queues are created by subscribing.
    public ValueTask<TopologyReport> EnsureTopologyAsync(TopologyMode mode, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (_gate)
        {
            var missing = _subscriptions.SelectMany(subscription => subscription.Spec.Topics).Prepend(Topic)
                .Distinct(StringComparer.Ordinal).Where(topic => !_topics.ContainsKey(topic)).ToList();
            if (mode == TopologyMode.Provision)
            {
                missing.ForEach(topic => _topics.Add(topic, new InMemoryTopic(topic)));
            }

            return ValueTask.FromResult(new TopologyReport(mode == TopologyMode.Validate ? missing : []));
        }
    }

    public ValueTask<HealthCheckResult> CheckHealthAsync(CancellationToken ct) => ValueTask.FromResult(HealthCheckResult.Healthy());

    // Completes when no message is queued or in a handler.
    internal Task WaitForIdleAsync(CancellationToken ct)
    {
        lock (_gate)
        {
            return _idle.Task.WaitAsync(ct);
        }
    }

    // The published messages that are envelopes of T, read with the envelope reader of T14.
    internal IReadOnlyList<T> PublishedEvents<T>()
        where T : IIntegrationEvent =>
        [.. Published.Select(message => _serializer.TryRead(message.Body.Span, out var envelope, out _) ? envelope.Data : null).OfType<T>()];

    // Hands an event to the subscriptions that take its type, as a broker would deliver it from another service; the envelope is written
    // with the writer of T14.
    internal ValueTask DeliverAsync<T>(T integrationEvent, TenantId tenant, PrincipalRef? initiator, string? partitionKey, CancellationToken ct)
        where T : IIntegrationEvent
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        ct.ThrowIfCancellationRequested();
        var entry = registry.EventTypes.FirstOrDefault(entry => entry.Type == integrationEvent.GetType())
            ?? throw new InvalidOperationException(
                $"Integration event type {integrationEvent.GetType()} is not registered: call PublishEventsFrom with its contracts assembly in AddYafMessaging.");
        var envelope = new Envelope(MessageId.New(), $"urn:yaf:{options.Value.App}:{options.Value.Service}", entry.WireName, time.GetUtcNow(), tenant,
            CorrelationId.New(), integrationEvent) { Initiator = initiator, PartitionKey = partitionKey };
        var message = new OutgoingMessage(envelope.Id.ToString(), entry.WireName, _serializer.Write(envelope)) { PartitionKey = partitionKey };
        lock (_gate)
        {
            Route(message, _subscriptions.Where(subscription => subscription.Takes(entry.WireName)));
        }

        return ValueTask.CompletedTask;
    }

    // Takes a dead letter out of the list and hands it to its queue again, with its delivery count started anew.
    internal ValueTask RedeliverAsync(Guid messageId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (_gate)
        {
            var index = _deadLetters.FindIndex(entry => entry.Letter.MessageId?.Value == messageId);
            if (index < 0)
            {
                throw new InvalidOperationException($"No dead letter has message id {messageId}.");
            }

            var (letter, message) = _deadLetters[index];
            _deadLetters.RemoveAt(index);
            Route(message, _subscriptions.Where(subscription => subscription.Spec.Queue == letter.Consumer));
        }

        return ValueTask.CompletedTask;
    }

    internal void Remove(InMemorySubscription subscription)
    {
        lock (_gate)
        {
            _subscriptions.Remove(subscription);
        }
    }

    internal void DeadLetter(string queue, OutgoingMessage message, int deliveryCount, string reason)
    {
        var letter = new DeadLetteredMessage(queue, reason, message.Body, deliveryCount, time.GetUtcNow())
        {
            MessageId = MessageId.TryParse(message.Id, CultureInfo.InvariantCulture, out var id) ? id : null,
            Type = message.Type,
            TenantId = _serializer.TryRead(message.Body.Span, out var envelope, out _) ? envelope.TenantId : null,
        };
        lock (_gate)
        {
            _deadLetters.Add((letter, message));
        }
    }

    // A message a subscription acknowledged, dead-lettered or dropped is no longer in flight.
    internal void Settled()
    {
        lock (_gate)
        {
            if (--_inFlight == 0)
            {
                _idle.TrySetResult();
            }
        }
    }

    private static TaskCompletionSource Idle()
    {
        var idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        idle.SetResult();
        return idle;
    }

    // Called under the lock.
    private void Route(OutgoingMessage message, IEnumerable<InMemorySubscription> subscriptions)
    {
        var now = time.GetUtcNow();
        foreach (var subscription in subscriptions)
        {
            if (_inFlight++ == 0)
            {
                _idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }

            subscription.Enqueue(message, now);
        }
    }
}
