using System.Diagnostics;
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
    private readonly HashSet<string> _deduplicationIds = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<InMemorySubscription.Delivery>> _held = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (OutgoingMessage Message, HashSet<string> Queues)> _routed = new(StringComparer.Ordinal);
    private int _inFlight;
    private long _busyPeriods;
    private TaskCompletionSource _idle = Idle();

    public string Name => "inmemory";

    public TransportCapabilities Capabilities => TransportCapabilities.Ordering | TransportCapabilities.Deduplication | TransportCapabilities.NativeDelay
        | TransportCapabilities.LongDelay | TransportCapabilities.Batching | TransportCapabilities.DeadLetter;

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
            if (message.DeduplicationId is { } deduplicationId && !_deduplicationIds.Add(deduplicationId))
            {
                // Seen before: dropped, as a broker with deduplication does.
                return ValueTask.CompletedTask;
            }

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
        lock (_gate)
        {
            // The messages a disposed subscription of this queue handed back are in flight again.
            var held = _held.Remove(spec.Queue, out var left) ? left : [];
            Track(held.Count);
            var subscription = new InMemorySubscription(this, spec, onMessage, time, options.Value.InMemory.MaxDeliveries, held);
            _subscriptions.Add(subscription);
            return subscription;
        }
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

    // How often the transport went from idle to busy: unchanged between two reads that each found it idle, it was idle all along.
    internal long BusyPeriods
    {
        get
        {
            lock (_gate)
            {
                return _busyPeriods;
            }
        }
    }

    // The published messages that are envelopes of T, read with the envelope reader of T14.
    internal IReadOnlyList<T> PublishedEvents<T>()
        where T : IIntegrationEvent =>
        [.. Published.Select(message => _serializer.TryRead(message.Body.Span, out var envelope, out _) ? envelope.Data : null).OfType<T>()];

    // Hands an event to the subscriptions that take its type, as a broker would deliver it from another service; the envelope is written
    // with the writer of T14 and carries the caller's trace, as the publisher's does.
    internal ValueTask DeliverAsync<T>(T integrationEvent, TenantId tenant, PrincipalRef? initiator, string? partitionKey, CancellationToken ct)
        where T : IIntegrationEvent
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        ct.ThrowIfCancellationRequested();
        var entry = registry.EventTypes.FirstOrDefault(entry => entry.Type == integrationEvent.GetType())
            ?? throw new InvalidOperationException(
                $"Integration event type {integrationEvent.GetType()} is not registered: call PublishEventsFrom with its contracts assembly in AddYafMessaging.");
        var activity = Activity.Current;
        var envelope = new Envelope(MessageId.New(), $"urn:yaf:{options.Value.App}:{options.Value.Service}", entry.WireName, time.GetUtcNow(), tenant,
            CorrelationId.New(), integrationEvent)
        {
            Initiator = initiator,
            PartitionKey = partitionKey,
            TraceParent = activity is { IdFormat: ActivityIdFormat.W3C } ? activity.Id : null,
            TraceState = activity is { IdFormat: ActivityIdFormat.W3C } ? activity.TraceStateString : null,
        };
        var message = new OutgoingMessage(envelope.Id.ToString(), entry.WireName, _serializer.Write(envelope))
        {
            PartitionKey = partitionKey is null ? null : tenant + ":" + partitionKey,
        };
        lock (_gate)
        {
            Route(message, _subscriptions.Where(subscription => subscription.Takes(entry.WireName)));
        }

        return ValueTask.CompletedTask;
    }

    // Takes a dead letter out of the list and hands it to its queue again, with its delivery count started anew. A message that is no dead
    // letter but was handed to subscriptions before goes to their queues again with the same id, as a broker's duplicate delivery.
    internal ValueTask RedeliverAsync(Guid messageId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (_gate)
        {
            var index = _deadLetters.FindIndex(entry => entry.Letter.MessageId?.Value == messageId);
            if (index >= 0)
            {
                var (letter, message) = _deadLetters[index];
                _deadLetters.RemoveAt(index);
                Route(message, _subscriptions.Where(subscription => subscription.Spec.Queue == letter.Consumer));
            }
            else if (_routed.TryGetValue(messageId.ToString(), out var routed))
            {
                Route(routed.Message, _subscriptions.Where(subscription => routed.Queues.Contains(subscription.Spec.Queue)));
            }
            else
            {
                throw new InvalidOperationException($"No message the transport delivered has message id {messageId}.");
            }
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

    // Called by DeadLetter before it records the letter; null outside the tests of Infrastructure.Tests, which hold the recording open with it.
    internal Action? BeforeDeadLetterRecorded { get; set; }

    internal void DeadLetter(string queue, OutgoingMessage message, int deliveryCount, string reason)
    {
        BeforeDeadLetterRecorded?.Invoke();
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

    // A message a subscription acknowledged or dead-lettered is no longer in flight.
    internal void Settled() => Track(-1);

    // Keeps what a disposed subscription had not settled for the next subscription of its queue; a held message is not in flight.
    internal void Hold(string queue, IReadOnlyList<InMemorySubscription.Delivery> deliveries)
    {
        lock (_gate)
        {
            if (deliveries.Count == 0)
            {
                return;
            }

            if (!_held.TryGetValue(queue, out var held))
            {
                _held.Add(queue, held = []);
            }

            held.AddRange(deliveries);
            Track(-deliveries.Count);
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
        if (!_routed.TryGetValue(message.Id, out var routed))
        {
            _routed.Add(message.Id, routed = (message, new HashSet<string>(StringComparer.Ordinal)));
        }

        foreach (var subscription in subscriptions)
        {
            routed.Queues.Add(subscription.Spec.Queue);
            Track(1);
            subscription.Enqueue(message, now);
        }
    }

    private void Track(int change)
    {
        lock (_gate)
        {
            var before = _inFlight;
            _inFlight += change;
            if (before == 0 && _inFlight > 0)
            {
                _busyPeriods++;
                _idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }
            else if (before > 0 && _inFlight == 0)
            {
                _idle.TrySetResult();
            }
        }
    }
}
