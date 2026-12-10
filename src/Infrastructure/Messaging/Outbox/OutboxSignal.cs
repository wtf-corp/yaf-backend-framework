using System.Threading.Channels;

namespace YAF.Infrastructure.Messaging.Outbox;

// The local wake-up of the host's relay (06 §3.1, wake-up). It keeps at most one pending signal, so the commits made while the relay works
// cost it one more claim, and Notify never blocks or throws.
internal sealed class OutboxSignal : IOutboxSignal
{
    private readonly Channel<bool> _pending = Channel.CreateBounded<bool>(
        new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true });

    public void Notify() => _pending.Writer.TryWrite(true);

    // Completes when a signal is pending, and takes it.
    internal Task WaitAsync(CancellationToken ct) => _pending.Reader.ReadAsync(ct).AsTask();
}
