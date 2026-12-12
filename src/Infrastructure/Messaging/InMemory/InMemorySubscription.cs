using YAF.Infrastructure.Messaging.Transports;

namespace YAF.Infrastructure.Messaging.InMemory;

// One subscription of the in-memory transport (06 §6.1, §7): the queued messages of its queue, handled up to MaxConcurrency at once and, when
// ordered, one message of a partition key at a time in the order they came. A message is not handled before its NotBefore, by the host's
// TimeProvider. A Retry, or an exception of the handler, puts the message back in its place at once with its delivery count raised, until
// Messaging:InMemory:MaxDeliveries; then, or on a DeadLetter settlement, the transport keeps it in its dead letters. Disposing takes no new
// message, lets the handlers in flight run to their end, returns only after their settlements are recorded (18 §2 item (ii)), and hands what
// is left, with delivery counts unchanged, back to the queue (06 §6.2).
internal sealed class InMemorySubscription : IAsyncDisposable
{
    private readonly Lock _gate = new();
    private readonly List<Delivery> _pending = [];
    private readonly HashSet<string> _busyKeys = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _stopping = new();
    private readonly TaskCompletionSource _drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly InMemoryTransport _transport;
    private readonly MessageHandler _onMessage;
    private readonly TimeProvider _time;
    private readonly int _maxDeliveries;
    private int _handling;
    private bool _stopped;
    private ITimer? _timer;

    // Called under the transport's lock; held are the messages a disposed subscription of the same queue handed back.
    public InMemorySubscription(
        InMemoryTransport transport, SubscriptionSpec spec, MessageHandler onMessage, TimeProvider time, int maxDeliveries, IEnumerable<Delivery> held)
    {
        _transport = transport;
        Spec = spec;
        _onMessage = onMessage;
        _time = time;
        _maxDeliveries = maxDeliveries;
        _pending.AddRange(held);
        Schedule();
    }

    public SubscriptionSpec Spec { get; }

    public bool Takes(string type) => Spec.Types.Contains(type);

    // The transport counts the message as in flight, under its lock, before it calls this.
    public void Enqueue(OutgoingMessage message, DateTimeOffset enqueuedAt)
    {
        lock (_gate)
        {
            _pending.Add(new Delivery(message, 1, enqueuedAt));
        }

        Schedule();
    }

    public async ValueTask DisposeAsync()
    {
        _transport.Remove(this);
        lock (_gate)
        {
            if (_stopped)
            {
                return;
            }

            _stopped = true;
            _timer?.Dispose();
            if (_handling == 0)
            {
                _drained.TrySetResult();
            }
        }

        await _stopping.CancelAsync().ConfigureAwait(false);
        await _drained.Task.ConfigureAwait(false);
        List<Delivery> left;
        lock (_gate)
        {
            left = [.. _pending];
            _pending.Clear();
        }

        _transport.Hold(Spec.Queue, left);
        _stopping.Dispose();
    }

    // Starts every queued message that is due, whose key is free, while there is room; sets the timer for the next one that is not due.
    private void Schedule()
    {
        lock (_gate)
        {
            if (_stopped)
            {
                return;
            }

            var now = _time.GetUtcNow();
            var blocked = new HashSet<string>(_busyKeys, StringComparer.Ordinal);
            DateTimeOffset? next = null;
            for (var index = 0; index < _pending.Count && _handling < Spec.MaxConcurrency; index++)
            {
                var delivery = _pending[index];
                var key = Spec.Ordered ? delivery.Message.PartitionKey : null;
                if (key is not null && !blocked.Add(key))
                {
                    continue;
                }

                if (delivery.Message.NotBefore is { } notBefore && notBefore > now)
                {
                    next = next is null || notBefore < next ? notBefore : next;
                    continue;
                }

                _pending.RemoveAt(index--);
                if (key is not null)
                {
                    _busyKeys.Add(key);
                }

                _handling++;
                // Not Task.Run: it would carry the caller's execution context, and the process span would be the caller's child (12 §4).
                _ = ThreadPool.UnsafeQueueUserWorkItem(_ => _ = RunAsync(delivery, key), null);
            }

            _timer?.Dispose();
            _timer = next is { } due ? _time.CreateTimer(_ => Schedule(), null, due - now, Timeout.InfiniteTimeSpan) : null;
        }
    }

    private async Task RunAsync(Delivery delivery, string? key)
    {
        var settlement = await HandleAsync(delivery).ConfigureAwait(false);
        var settled = false;
        lock (_gate)
        {
            if (key is not null)
            {
                _busyKeys.Remove(key);
            }

            if (settlement.Kind == SettlementKind.Retry && _stopped)
            {
                // Stopped under its handler: back to the queue as it was.
                _pending.Insert(0, delivery);
            }
            else if (settlement.Kind == SettlementKind.Retry && delivery.Count < _maxDeliveries)
            {
                _pending.Insert(0, delivery with { Count = delivery.Count + 1 });
            }
            else
            {
                settled = true;
            }
        }

        if (settled && settlement.Kind != SettlementKind.Ack)
        {
            _transport.DeadLetter(Spec.Queue, delivery.Message, delivery.Count, settlement.Reason ?? "Messaging:InMemory:MaxDeliveries");
        }

        if (settled)
        {
            _transport.Settled();
        }

        // Only now, with the settlement recorded, may a disposal waiting for this handler return (18 §2 item (ii)).
        lock (_gate)
        {
            if (--_handling == 0 && _stopped)
            {
                _drained.TrySetResult();
            }
        }

        Schedule();
    }

    private async ValueTask<Settlement> HandleAsync(Delivery delivery)
    {
        var message = delivery.Message;
        var incoming = new IncomingMessage(message.Id, message.Type, message.Body, delivery.Count, delivery.EnqueuedAt)
        {
            ContentType = message.ContentType,
            Headers = message.Headers,
            PartitionKey = message.PartitionKey,
            DeduplicationId = message.DeduplicationId,
            NotBefore = message.NotBefore,
        };
        try
        {
            return await _onMessage(incoming, _stopping.Token).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // A handler that throws, or is stopped, has not handled the message: it is delivered again, as a broker does when its consumer fails.
            return Settlement.Retry;
        }
    }

    internal sealed record Delivery(OutgoingMessage Message, int Count, DateTimeOffset EnqueuedAt);
}
