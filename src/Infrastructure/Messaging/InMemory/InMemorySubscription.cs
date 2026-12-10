using System.Threading.Channels;
using YAF.Infrastructure.Messaging.Transports;

namespace YAF.Infrastructure.Messaging.InMemory;

// One subscription of the in-memory transport (06 §6.1): a channel of the messages for its queue, handled one at a time. A Retry, or an
// exception of the handler, puts the message back at once with its delivery count raised, until Messaging:InMemory:MaxDeliveries; then, or
// on a DeadLetter settlement, the transport keeps it in its dead letters. Order per key and concurrency come with T62.
internal sealed class InMemorySubscription : IAsyncDisposable
{
    private readonly Channel<Delivery> _queue = Channel.CreateUnbounded<Delivery>(new UnboundedChannelOptions { SingleReader = true });
    private readonly CancellationTokenSource _stopping = new();
    private readonly InMemoryTransport _transport;
    private readonly MessageHandler _onMessage;
    private readonly int _maxDeliveries;
    private readonly Task _pump;

    public InMemorySubscription(InMemoryTransport transport, SubscriptionSpec spec, MessageHandler onMessage, int maxDeliveries)
    {
        _transport = transport;
        Spec = spec;
        _onMessage = onMessage;
        _maxDeliveries = maxDeliveries;
        _pump = Task.Run(PumpAsync);
    }

    public SubscriptionSpec Spec { get; }

    public bool Takes(string type) => Spec.Types.Contains(type);

    // The transport counts the message as in flight before it calls this.
    public void Enqueue(OutgoingMessage message, DateTimeOffset enqueuedAt) => _queue.Writer.TryWrite(new Delivery(message, 1, enqueuedAt));

    // Messages still queued when the subscription stops are dropped and no longer in flight; T62 returns them to the queue instead.
    public async ValueTask DisposeAsync()
    {
        _transport.Remove(this);
        await _stopping.CancelAsync().ConfigureAwait(false);
        await _pump.ConfigureAwait(false);
        while (_queue.Reader.TryRead(out _))
        {
            _transport.Settled();
        }

        _stopping.Dispose();
    }

    private async Task PumpAsync()
    {
        try
        {
            await foreach (var delivery in _queue.Reader.ReadAllAsync(_stopping.Token).ConfigureAwait(false))
            {
                var settlement = await HandleAsync(delivery).ConfigureAwait(false);
                if (settlement.Kind == SettlementKind.Retry && _stopping.IsCancellationRequested)
                {
                    // Stopped under its handler: back to the queue as it was, for DisposeAsync.
                    _queue.Writer.TryWrite(delivery);
                    break;
                }

                if (settlement.Kind == SettlementKind.Retry && delivery.Count < _maxDeliveries)
                {
                    _queue.Writer.TryWrite(delivery with { Count = delivery.Count + 1 });
                    continue;
                }

                if (settlement.Kind != SettlementKind.Ack)
                {
                    _transport.DeadLetter(Spec.Queue, delivery.Message, delivery.Count, settlement.Reason ?? "Messaging:InMemory:MaxDeliveries");
                }

                _transport.Settled();
            }
        }
        catch (OperationCanceledException) when (_stopping.IsCancellationRequested)
        {
            // The subscription was disposed.
        }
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

    private sealed record Delivery(OutgoingMessage Message, int Count, DateTimeOffset EnqueuedAt);
}
