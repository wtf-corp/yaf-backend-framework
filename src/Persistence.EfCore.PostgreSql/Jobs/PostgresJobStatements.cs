using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using YAF.Infrastructure.Jobs;
using YAF.Persistence.EfCore.Jobs;

namespace YAF.Persistence.EfCore.PostgreSql.Jobs;

/// <summary>
/// The statements of <c>yaf_jobs</c> on PostgreSQL (<c>07</c> §1; plan 0032, "How a row is written"). A row is inserted with
/// <c>INSERT … ON CONFLICT DO NOTHING</c> on the context's connection and in its transaction: the unique index of the deduplication key, over
/// the pending and running rows, makes a duplicate write nothing instead of raising an error that would abort the transaction, and a second
/// writer of the same key waits for the first one's commit. A claim is one <c>UPDATE … RETURNING</c> whose candidates are locked with
/// <c>FOR UPDATE SKIP LOCKED</c> (research §3), as the outbox's claim is, in a transaction of its own under the settings of the scope: the
/// runner's elevation lets it claim the rows of every tenant and of none, and without it row-level security leaves it none. Registered by <c>AddYafPostgres</c> for a context that implements
/// <see cref="IJobsDbContext"/>.
/// </summary>
/// <param name="db">The scope's jobs context.</param>
internal sealed class PostgresJobStatements(YafDbContext db) : IJobStatements
{
    public bool TryInsert(JobRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        // One statement, every value a parameter; only the table's name, from the model, is in the text.
        var sql = "INSERT INTO " + Table() + " (id, tenant_id, name, queue, payload, initiator, correlation_id, trace_parent, not_before, attempts,"
            + " max_attempts, claim_no, timeout, claimed_by, claimed_until, last_error, dedup_key, created_at, completed_at, status)"
            + " VALUES ({0}, {1}, {2}, {3}, CAST({4} AS jsonb), {5}, {6}, {7}, {8}, {9}, {10}, {11}, {12}, {13}, {14}, {15}, {16}, {17}, {18},"
            + " {19}) ON CONFLICT DO NOTHING";
        object?[] parameters =
        [
            row.Id, row.Tenant, row.Name, row.Queue, row.Payload, row.Initiator, row.CorrelationId, row.TraceParent, row.NotBefore, row.Attempts,
            row.MaxAttempts, row.ClaimNumber, row.Timeout, row.ClaimedBy, row.ClaimedUntil, row.LastError, row.DeduplicationKey, row.CreatedAt,
            row.CompletedAt, row.Status,
        ];
        return db.Database.ExecuteSqlRaw(sql, parameters!) == 1;
    }

    public async Task<IReadOnlyList<JobRow>> ClaimAsync(JobClaim claim, DateTimeOffset now, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(claim);
        var table = Table();

        // One statement, every value a parameter; only the table's name, from the model, is in the text. Each half of the candidates' search
        // matches the filter of its partial index; in SET, claimed.status is the row's state before the claim.
        var sql = "UPDATE " + table + " AS claimed SET status = 'running', claimed_by = {0}, claimed_until = {1}, claim_no = claimed.claim_no + 1,"
            + " attempts = claimed.attempts + CASE WHEN claimed.status = 'running' THEN 1 ELSE 0 END WHERE claimed.id IN ("
            + "SELECT candidate.id FROM " + table + " AS candidate WHERE candidate.queue = {2}"
            + " AND ((candidate.status = 'pending' AND candidate.not_before <= {3}) OR (candidate.status = 'running' AND candidate.claimed_until < {3}))"
            + " ORDER BY candidate.not_before, candidate.id LIMIT {4} FOR UPDATE SKIP LOCKED)"
            + " RETURNING claimed.*";
        object[] parameters = [claim.Holder, now + claim.Duration, claim.Queue, now, claim.BatchSize];

        return await db.Database.CreateExecutionStrategy().ExecuteAsync(
                async token =>
                {
                    var transaction = await db.Database.BeginTransactionAsync(token).ConfigureAwait(false);
                    await using (transaction.ConfigureAwait(false))
                    {
                        var rows = await db.Set<JobRow>().FromSqlRaw(sql, parameters).AsNoTracking().ToListAsync(token).ConfigureAwait(false);
                        await transaction.CommitAsync(token).ConfigureAwait(false);
                        return (IReadOnlyList<JobRow>)[.. rows.OrderBy(row => row.NotBefore).ThenBy(row => row.Id)];
                    }
                },
                ct)
            .ConfigureAwait(false);
    }

    private string Table()
    {
        var entityType = db.Model.FindEntityType(typeof(JobRow))!;
        return db.GetService<ISqlGenerationHelper>().DelimitIdentifier(entityType.GetTableName()!, entityType.GetSchema());
    }
}
