using System.Collections.Concurrent;
using System.Threading.Channels;

namespace YAF.Infrastructure.Jobs;

// The local wake-up of the host's job runners (07 §1.1, wake-up). Every queue's runner waits on a pending signal of its own, so one Notify
// wakes the runner of each queue; it keeps at most one per queue, so the commits made while a runner works cost it one more claim, and Notify
// never blocks or throws.
internal sealed class JobSignal : IJobSignal
{
    private readonly ConcurrentDictionary<string, Channel<bool>> _pending = new(StringComparer.Ordinal);

    public void Notify()
    {
        foreach (var channel in _pending.Values)
        {
            channel.Writer.TryWrite(true);
        }
    }

    // Completes when a signal is pending for the queue's runner, and takes it.
    internal Task WaitAsync(string queue, CancellationToken ct) => _pending.GetOrAdd(queue, static _ => Create()).Reader.ReadAsync(ct).AsTask();

    private static Channel<bool> Create() =>
        Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true });
}
