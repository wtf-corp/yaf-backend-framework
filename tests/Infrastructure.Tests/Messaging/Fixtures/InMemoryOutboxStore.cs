using YAF.Core.Ids;
using YAF.Infrastructure.Messaging.Outbox;

namespace Infrastructure.Tests.Messaging.Fixtures;

// The outbox store of the relay tests (plan 0027, T18): claims due rows by id, leaving out a row whose key has an earlier unpublished row, as
// the persistence package's store does, holds them until the claim expires, and lets a test await what the relay has done so far.
internal sealed class InMemoryOutboxStore(TimeProvider time) : IOutboxStore
{
    private readonly Lock _gate = new();
    private readonly List<OutboxMessage> _rows = [];
    private readonly Dictionary<MessageId, DateTimeOffset> _claimedUntil = [];
    private readonly List<MessageId> _published = [];
    private readonly List<int> _measured = [];
    private readonly List<(Func<bool> Done, TaskCompletionSource Reached)> _waiters = [];
    private int _claims;

    public Exception? FailNextClaim { get; set; }

    // Thrown by each release of the claims, as by a store that fails while the relay stops.
    public Exception? FailRelease { get; set; }

    public int Claims
    {
        get
        {
            lock (_gate)
            {
                return _claims;
            }
        }
    }

    // The open rows each measurement of the relay found, in order.
    public IReadOnlyList<int> Measured
    {
        get
        {
            lock (_gate)
            {
                return [.. _measured];
            }
        }
    }

    public IReadOnlyList<MessageId> Published
    {
        get
        {
            lock (_gate)
            {
                return [.. _published];
            }
        }
    }

    public void Add(OutboxMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        lock (_gate)
        {
            _rows.Add(message);
        }
    }

    public ValueTask<IReadOnlyList<OutboxMessage>> ClaimAsync(OutboxClaim claim, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(claim);
        lock (_gate)
        {
            _claims++;
            Changed();
            if (FailNextClaim is { } failure)
            {
                FailNextClaim = null;
                throw failure;
            }

            var now = time.GetUtcNow();
            var due = _rows.Where(row => !_published.Contains(row.Id) && row.NotBefore <= now
                    && (!_claimedUntil.TryGetValue(row.Id, out var until) || until < now)
                    && (row.PartitionKey is null || !_rows.Any(earlier => earlier.PartitionKey == row.PartitionKey
                        && earlier.Id.Value < row.Id.Value && !_published.Contains(earlier.Id))))
                .OrderBy(row => row.Id.Value).Take(claim.BatchSize).ToList();
            due.ForEach(row => _claimedUntil[row.Id] = now + claim.Duration);
            return ValueTask.FromResult<IReadOnlyList<OutboxMessage>>(due);
        }
    }

    public ValueTask MarkPublishedAsync(MessageId id, CancellationToken ct)
    {
        lock (_gate)
        {
            _published.Add(id);
            _claimedUntil.Remove(id);
            Changed();
        }

        return ValueTask.CompletedTask;
    }

    public ValueTask RecordFailureAsync(MessageId id, int attempts, DateTimeOffset notBefore, string lastError, bool park, CancellationToken ct) =>
        throw new NotSupportedException();

    // Clears the claims of the holder, as the relay does when the host stops; this store keeps one claim per row and the relay tests run one relay.
    public ValueTask ReleaseClaimsAsync(string holder, CancellationToken ct)
    {
        lock (_gate)
        {
            if (FailRelease is { } failure)
            {
                throw failure;
            }

            _claimedUntil.Clear();
            Changed();
        }

        return ValueTask.CompletedTask;
    }

    // The rows not yet published and when the oldest was created; this store parks nothing.
    public ValueTask<OutboxBacklog> MeasureAsync(CancellationToken ct)
    {
        lock (_gate)
        {
            var open = _rows.Where(row => !_published.Contains(row.Id)).ToList();
            _measured.Add(open.Count);
            Changed();
            return ValueTask.FromResult(new OutboxBacklog(open.Count, 0, open.Count == 0 ? null : open.Min(row => row.CreatedAt)));
        }
    }

    // Completes once the condition holds; it is checked now and after each claim and mark.
    public Task UntilAsync(Func<InMemoryOutboxStore, bool> condition, CancellationToken ct)
    {
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            _waiters.Add((() => condition(this), reached));
            Changed();
        }

        return reached.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
    }

    private void Changed()
    {
        foreach (var waiter in _waiters.Where(waiter => waiter.Done()).ToList())
        {
            _waiters.Remove(waiter);
            waiter.Reached.SetResult();
        }
    }
}
