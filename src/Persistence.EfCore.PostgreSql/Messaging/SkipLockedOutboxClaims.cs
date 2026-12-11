using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using YAF.Infrastructure.Messaging.Outbox;
using YAF.Persistence.EfCore.Messaging;

namespace YAF.Persistence.EfCore.PostgreSql.Messaging;

/// <summary>
/// Claims due rows of <c>yaf_outbox</c> with one <c>UPDATE</c> whose candidate rows are locked with <c>FOR UPDATE SKIP LOCKED</c> in the
/// order of their ids (<c>06</c> §3.1 step 1; research §3), so that two relays never claim the same row. A candidate is neither published,
/// parked nor discarded, is due, and its claim is absent or expired. A candidate with a partition key is left out while an earlier row of its
/// tenant and key is neither published nor discarded, also one another relay holds locked, unless that row is parked and its type continues
/// past a parked row (<c>06</c> §3.1, "Parked rows and order"). So a batch holds at most the first open row of each tenant and key, and no
/// tenant's open or parked row holds back another's. The statement runs in a transaction of its own, under the settings of the scope: the relay's standing elevation lets it claim the rows of every tenant, and
/// without it row-level security leaves it none. Registered by <c>AddYafPostgres</c> for a context that implements
/// <see cref="IOutboxDbContext"/>.
/// </summary>
/// <param name="db">The scope's outbox context.</param>
/// <param name="timeProvider">Gives the time the claim is due against and expires from.</param>
internal sealed class SkipLockedOutboxClaims(YafDbContext db, TimeProvider timeProvider) : IOutboxClaims
{
    public async Task<IReadOnlyList<OutboxRow>> ClaimAsync(OutboxClaim claim, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(claim);
        var entityType = db.Model.FindEntityType(typeof(OutboxRow))!;
        var table = db.GetService<ISqlGenerationHelper>().DelimitIdentifier(entityType.GetTableName()!, entityType.GetSchema());

        // One statement, every value a parameter; only the table's name, from the model, is in the text.
        var sql = "UPDATE " + table + " AS claimed SET claimed_by = {0}, claimed_until = {1} WHERE claimed.id IN ("
            + "SELECT candidate.id FROM " + table + " AS candidate"
            + " WHERE candidate.published_at IS NULL AND candidate.parked_at IS NULL AND candidate.discarded_at IS NULL"
            + " AND candidate.not_before <= {2} AND (candidate.claimed_until IS NULL OR candidate.claimed_until < {2})"
            + " AND (candidate.partition_key IS NULL OR NOT EXISTS (SELECT 1 FROM " + table + " AS earlier"
            + " WHERE earlier.tenant_id = candidate.tenant_id AND earlier.partition_key = candidate.partition_key AND earlier.id < candidate.id"
            + " AND earlier.published_at IS NULL AND earlier.discarded_at IS NULL"
            + " AND NOT (earlier.parked_at IS NOT NULL AND earlier.type = ANY ({3}))))"
            + " ORDER BY candidate.id LIMIT {4} FOR UPDATE SKIP LOCKED)"
            + " RETURNING claimed.id AS \"Value\"";
        var now = timeProvider.GetUtcNow();
        object[] parameters = [claim.Holder, now + claim.Duration, now, claim.SkipAndContinueTypes.ToArray(), claim.BatchSize];
        var outbox = ((IOutboxDbContext)db).Outbox;

        return await db.Database.CreateExecutionStrategy().ExecuteAsync(
                async token =>
                {
                    var transaction = await db.Database.BeginTransactionAsync(token).ConfigureAwait(false);
                    await using (transaction.ConfigureAwait(false))
                    {
                        var ids = await db.Database.SqlQueryRaw<Guid>(sql, parameters).ToListAsync(token).ConfigureAwait(false);
                        if (ids.Count == 0)
                        {
                            return [];
                        }

                        var rows = await outbox.AsNoTracking().Where(row => ids.Contains(row.Id)).OrderBy(row => row.Id).ToListAsync(token)
                            .ConfigureAwait(false);
                        await transaction.CommitAsync(token).ConfigureAwait(false);
                        return rows;
                    }
                },
                ct)
            .ConfigureAwait(false);
    }
}
