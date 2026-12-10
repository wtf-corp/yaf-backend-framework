using YAF.Core.Ids;
using YAF.Infrastructure.Messaging.Outbox;

namespace Infrastructure.Tests.Messaging.Fixtures;

// The outbox store of the publisher tests (plan 0027, T16): keeps every row it is given and, without a unit of work, throws as the persistence
// package's store does (06 §3). The relay's methods are not used here.
internal sealed class RecordingOutboxStore : IOutboxStore
{
    private readonly List<OutboxMessage> _added = [];

    public bool InUnitOfWork { get; set; } = true;

    public IReadOnlyList<OutboxMessage> Added => _added;

    public void Add(OutboxMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (!InUnitOfWork)
        {
            throw new InvalidOperationException("No unit of work is active in this scope.");
        }

        _added.Add(message);
    }

    public ValueTask<IReadOnlyList<OutboxMessage>> ClaimAsync(OutboxClaim claim, CancellationToken ct) => throw new NotSupportedException();

    public ValueTask MarkPublishedAsync(MessageId id, CancellationToken ct) => throw new NotSupportedException();

    public ValueTask RecordFailureAsync(MessageId id, int attempts, DateTimeOffset notBefore, string lastError, bool park, CancellationToken ct) =>
        throw new NotSupportedException();

    public ValueTask ReleaseClaimsAsync(string holder, CancellationToken ct) => throw new NotSupportedException();

    public ValueTask<OutboxBacklog> MeasureAsync(CancellationToken ct) => throw new NotSupportedException();
}
