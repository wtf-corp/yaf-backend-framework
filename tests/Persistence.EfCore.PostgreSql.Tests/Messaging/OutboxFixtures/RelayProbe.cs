using System.Collections.Concurrent;
using YAF.Core.Ids;
using YAF.Infrastructure.Messaging.Outbox;

namespace Persistence.EfCore.PostgreSql.Tests.Messaging.OutboxFixtures;

// What the relay of a host does with its outbox store: the rows it marked published, in the order it marked them, in a log that probes of
// several hosts may share. With MarkDelay, the relay waits that long between a publish and its mark, so that a relay of another host has the
// time to overtake it. With Crash, the relay stops at the mark of a row it has published, as a process that dies at that point does: the mark
// never happens and the claims are not released.
internal sealed class RelayProbe
{
    public ConcurrentQueue<Guid> Marked { get; init; } = new();

    public TimeSpan MarkDelay { get; init; }

    public bool Crash { get; init; }

    // Completes when the relay has published a row and reached its mark.
    public TaskCompletionSource MarkReached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    // The host's store with the probe in front of it.
    public IOutboxStore Watch(IOutboxStore store) => new Store(store, this);

    private sealed class Store(IOutboxStore inner, RelayProbe probe) : IOutboxStore
    {
        public void Add(OutboxMessage message) => inner.Add(message);

        public ValueTask<IReadOnlyList<OutboxMessage>> ClaimAsync(OutboxClaim claim, CancellationToken ct) => inner.ClaimAsync(claim, ct);

        public async ValueTask MarkPublishedAsync(MessageId id, CancellationToken ct)
        {
            probe.MarkReached.TrySetResult();
            await Task.Delay(probe.Crash ? Timeout.InfiniteTimeSpan : probe.MarkDelay, TimeProvider.System, ct).ConfigureAwait(false);

            // Logged before the mark commits: once it has, a relay may claim the next row of the key and log its mark first.
            probe.Marked.Enqueue(id.Value);
            await inner.MarkPublishedAsync(id, ct).ConfigureAwait(false);
        }

        public ValueTask<OutboxBacklog> MeasureAsync(CancellationToken ct) => inner.MeasureAsync(ct);

        public ValueTask RecordFailureAsync(MessageId id, int attempts, DateTimeOffset notBefore, string lastError, bool park, CancellationToken ct)
            => inner.RecordFailureAsync(id, attempts, notBefore, lastError, park, ct);

        public ValueTask ReleaseClaimsAsync(string holder, CancellationToken ct)
            => probe.Crash ? ValueTask.CompletedTask : inner.ReleaseClaimsAsync(holder, ct);
    }
}
