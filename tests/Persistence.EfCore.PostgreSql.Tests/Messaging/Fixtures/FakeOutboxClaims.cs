using Microsoft.EntityFrameworkCore;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using YAF.Infrastructure.Messaging.Outbox;
using YAF.Persistence.EfCore.Messaging;

namespace Persistence.EfCore.PostgreSql.Tests.Messaging.Fixtures;

// Claims through the scope's context and leaves the rows tracked, as a provider's claim may: the unclaimed open rows in the order of their ids,
// without the locks and the order per key of the real claim (T30).
internal sealed class FakeOutboxClaims(CourseContext db, TimeProvider timeProvider) : IOutboxClaims
{
    public async Task<IReadOnlyList<OutboxRow>> ClaimAsync(OutboxClaim claim, CancellationToken ct)
    {
        var rows = await db.Outbox.Where(row => row.PublishedAt == null && row.ClaimedBy == null).OrderBy(row => row.Id).Take(claim.BatchSize)
            .ToListAsync(ct).ConfigureAwait(true);
        foreach (var row in rows)
        {
            (row.ClaimedBy, row.ClaimedUntil) = (claim.Holder, timeProvider.GetUtcNow() + claim.Duration);
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(true);
        return rows;
    }
}
