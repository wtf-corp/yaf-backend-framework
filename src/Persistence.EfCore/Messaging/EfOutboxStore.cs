using Microsoft.EntityFrameworkCore;
using YAF.Core.Ids;
using YAF.Infrastructure.Messaging.Outbox;

namespace YAF.Persistence.EfCore.Messaging;

/// <summary>
/// Writes and reads <c>yaf_outbox</c> through the unit-of-work context (<c>06</c> §3, §3.1 steps 3–4). A published row goes through the change
/// tracker into the transaction of the unit of work open on the context, so it commits with the change, a rollback leaves none, and a retried
/// attempt, which starts with a cleared change tracker, writes it once (<c>04</c> §11). Each write of the relay is one statement in a
/// transaction of its own; a claim comes from <see cref="IOutboxClaims"/>, and the change tracker is cleared after each batch, because the
/// relay's scope lives as long as the host. A row is refused in any other transaction, such as a query transaction, which saves nothing.
/// </summary>
/// <param name="db">The unit-of-work context; it implements <see cref="IOutboxDbContext"/>.</param>
/// <param name="claims">Gives the claim of the provider package; resolved at the first claim, so a scope that only publishes needs none.</param>
/// <param name="timeProvider">Gives the time a row is published, parked or claimed.</param>
internal sealed class EfOutboxStore(YafDbContext db, Func<IOutboxClaims> claims, TimeProvider timeProvider) : IOutboxStore
{
    private DbSet<OutboxRow> Outbox => ((IOutboxDbContext)db).Outbox;

    // OutboxMessage.DeduplicationId is not stored, by the owner's decision of 2026-12-10, #1442 (option a): DeduplicationId is not carried
    // through the outbox; 06 §3 has no column for it; a nullable column may come with the SQS FIFO adapter after 1.0. A claimed row has none.
    public void Add(OutboxMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (!db.InUnitOfWork)
        {
            throw new InvalidOperationException(
                $"No unit of work is active on {db.GetType().Name}: integration event {message.Type} is published in the unit of work of a command, never in a query or outside one.");
        }

        Outbox.Add(new OutboxRow
        {
            Id = message.Id.Value,
            TenantId = message.TenantId.Value,
            Type = message.Type,
            PartitionKey = message.PartitionKey,
            Envelope = message.Envelope,
            CreatedAt = message.CreatedAt,
            NotBefore = message.NotBefore,
            Attempts = message.Attempts,
        });
    }

    // The rows of yaf_outbox tracked by db: Add leaves each row it writes tracked until the scope ends, and the unit of work signals the
    // relay after a commit that tracks more of them than its transaction began with.
    internal static int TrackedRows(YafDbContext db) => db.ChangeTracker.Entries<OutboxRow>().Count();

    public async ValueTask<IReadOnlyList<OutboxMessage>> ClaimAsync(OutboxClaim claim, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(claim);
        try
        {
            var rows = await claims().ClaimAsync(claim, ct).ConfigureAwait(false);
            return [.. rows.Select(row => new OutboxMessage(
                MessageId.From(row.Id), TenantId.From(row.TenantId), row.Type, row.Envelope, row.CreatedAt)
            {
                PartitionKey = row.PartitionKey,
                NotBefore = row.NotBefore,
                Attempts = row.Attempts,
            })];
        }
        finally
        {
            db.ChangeTracker.Clear();
        }
    }

    public async ValueTask MarkPublishedAsync(MessageId id, CancellationToken ct)
    {
        var now = timeProvider.GetUtcNow();
        await WriteAsync(token => Outbox.Where(row => row.Id == id.Value)
            .ExecuteUpdateAsync(row => row.SetProperty(r => r.PublishedAt, now).SetProperty(r => r.ClaimedBy, (string?)null)
                .SetProperty(r => r.ClaimedUntil, (DateTimeOffset?)null), token), ct)
            .ConfigureAwait(false);
    }

    public async ValueTask RecordFailureAsync(MessageId id, int attempts, DateTimeOffset notBefore, string lastError, bool park, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(lastError);
        DateTimeOffset? parkedAt = park ? timeProvider.GetUtcNow() : null;
        await WriteAsync(token => Outbox.Where(row => row.Id == id.Value)
            .ExecuteUpdateAsync(row => row.SetProperty(r => r.Attempts, attempts).SetProperty(r => r.NotBefore, notBefore)
                .SetProperty(r => r.LastError, lastError).SetProperty(r => r.ParkedAt, r => parkedAt ?? r.ParkedAt)
                .SetProperty(r => r.ClaimedBy, (string?)null).SetProperty(r => r.ClaimedUntil, (DateTimeOffset?)null), token), ct)
            .ConfigureAwait(false);
    }

    public async ValueTask ReleaseClaimsAsync(string holder, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrEmpty(holder);
        await WriteAsync(token => Outbox.Where(row => row.ClaimedBy == holder)
            .ExecuteUpdateAsync(
                row => row.SetProperty(r => r.ClaimedBy, (string?)null).SetProperty(r => r.ClaimedUntil, (DateTimeOffset?)null), token), ct)
            .ConfigureAwait(false);
    }

    public async ValueTask<OutboxBacklog> MeasureAsync(CancellationToken ct)
    {
        var backlog = await Outbox.AsNoTracking()
            .Where(row => row.PublishedAt == null && row.DiscardedAt == null)
            .GroupBy(_ => 1)
            .Select(open => new
            {
                Pending = open.Count(),
                Parked = open.Count(row => row.ParkedAt != null),
                Oldest = open.Min(row => (DateTimeOffset?)row.CreatedAt),
            })
            .SingleOrDefaultAsync(ct)
            .ConfigureAwait(false);
        return backlog is null ? new OutboxBacklog(0, 0, null) : new OutboxBacklog(backlog.Pending, backlog.Parked, backlog.Oldest);
    }

    // One write of the relay, in a transaction of its own inside the context's execution strategy.
    private Task WriteAsync(Func<CancellationToken, Task<int>> write, CancellationToken ct)
        => db.Database.CreateExecutionStrategy().ExecuteAsync(
            async token =>
            {
                var transaction = await db.Database.BeginTransactionAsync(token).ConfigureAwait(false);
                await using (transaction.ConfigureAwait(false))
                {
                    await write(token).ConfigureAwait(false);
                    await transaction.CommitAsync(token).ConfigureAwait(false);
                }
            },
            ct);
}
