using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using YAF.Application.Context;
using YAF.Infrastructure.Jobs;
using YAF.Infrastructure.Jobs.Cron;

namespace YAF.Persistence.EfCore.Jobs;

/// <summary>
/// Records the occurrences of cron jobs in <c>yaf_cron_occurrences</c> (<c>07</c> §3; plan 0032, T47). A triggered occurrence is written
/// together with its <c>yaf_jobs</c> row, by the provider's <see cref="IJobStatements.TryInsert"/>, in one transaction of the store's own: the
/// occurrence goes first, so of the instances that trigger it the first to commit wins, and a loser is told by the unique violation of the
/// key (SQL state <c>23505</c>, as <c>EfInboxStore</c> reads it), its transaction rolled back with nothing written. A job row whose deduplication key an open job holds is not written, and the
/// occurrence then keeps no job id. The job row has no tenant,
/// so triggering needs an elevation; the store checks that itself, since with row-level security off its check is the one layer left (plan
/// 0032, "What isolates yaf_jobs"). The occurrences hold names and instants and no tenant's data.
/// </summary>
/// <param name="db">The scope's context; it implements <see cref="IJobsDbContext"/>.</param>
/// <param name="statements">The provider's statements on the context.</param>
/// <param name="timeProvider">Gives the time an occurrence is recorded.</param>
internal sealed class EfCronOccurrenceStore(YafDbContext db, IJobStatements statements, TimeProvider timeProvider) : ICronOccurrenceStore
{
    // SQLSTATE of a unique violation (PostgreSQL unique_violation).
    private const string UniqueViolation = "23505";

    // The most skipped occurrences one transaction writes (the owner's decision of 2026-12-17 on #1719).
    private const int SkippedBatchSize = 500;

    public async ValueTask<DateTimeOffset?> LastAsync(string jobName, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrEmpty(jobName);
        return await db.Set<CronOccurrenceRow>().AsNoTracking()
            .Where(row => row.JobName == jobName)
            .MaxAsync(row => (DateTimeOffset?)row.ScheduledFor, ct)
            .ConfigureAwait(false);
    }

    public async ValueTask<bool> TryTriggerAsync(string jobName, DateTimeOffset scheduledFor, StoredJob job, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrEmpty(jobName);
        ArgumentNullException.ThrowIfNull(job);
        if (!db.IsCrossTenant)
        {
            throw new InvalidOperationException(
                $"Cron job {jobName} is triggered outside an elevation: its job row has no tenant, and the trigger writes it under its elevation.");
        }

        if (job.Tenant is not null)
        {
            throw new ArgumentException($"The job row of cron job {jobName} has a tenant: a cron job runs without one.", nameof(job));
        }

        var occurrence = new CronOccurrenceRow
        {
            JobName = jobName, ScheduledFor = scheduledFor.ToUniversalTime(), Status = "triggered", JobId = job.Id.Value,
            CreatedAt = timeProvider.GetUtcNow(),
        };
        return await WriteAsync(
            [occurrence],
            token => statements.TryInsert(new JobRow
            {
                Id = job.Id.Value,
                Name = job.Name,
                Queue = job.Queue,
                Payload = job.Payload,
                Initiator = job.Initiator is { } initiator ? $"{Kind(initiator.Kind)}:{initiator.Id.Value}" : null,
                CorrelationId = job.CorrelationId.Value,
                TraceParent = job.TraceParent,
                NotBefore = job.NotBefore.ToUniversalTime(),
                Attempts = job.Attempts,
                MaxAttempts = job.MaxAttempts,
                Timeout = job.Timeout,
                DeduplicationKey = job.DeduplicationKey,
                CreatedAt = job.CreatedAt,
                Status = "pending",
            })
                ? Task.CompletedTask
                : Recorded(occurrence).ExecuteUpdateAsync(setters => setters.SetProperty(row => row.JobId, (Guid?)null), token),
            ct).ConfigureAwait(false);
    }

    public async ValueTask<int> RecordSkippedAsync(string jobName, IReadOnlyCollection<DateTimeOffset> scheduledFor, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrEmpty(jobName);
        ArgumentNullException.ThrowIfNull(scheduledFor);
        var now = timeProvider.GetUtcNow();

        // Oldest first, each batch in a transaction of its own: LastAsync reads the latest recorded occurrence, so a batch that fails leaves
        // none recorded after an occurrence it left out.
        var recorded = 0;
        foreach (var batch in scheduledFor.Select(instant => instant.ToUniversalTime()).Distinct().Order().Chunk(SkippedBatchSize))
        {
            recorded += await RecordSkippedBatchAsync(jobName, batch, now, ct).ConfigureAwait(false);
        }

        return recorded;
    }

    public async ValueTask<int> PurgeAsync(DateTimeOffset before, CancellationToken ct)
    {
        var at = before.ToUniversalTime();
        var occurrences = db.Set<CronOccurrenceRow>();
        return await InTransactionAsync(
            async (transaction, token) =>
            {
                var purged = await occurrences
                    .Where(row => row.CreatedAt < at
                        && row.ScheduledFor < occurrences.Where(latest => latest.JobName == row.JobName).Max(latest => latest.ScheduledFor))
                    .ExecuteDeleteAsync(token)
                    .ConfigureAwait(false);
                await transaction.CommitAsync(token).ConfigureAwait(false);
                return purged;
            },
            ct).ConfigureAwait(false);
    }

    // Records one batch of skipped occurrences in one transaction and returns how many it wrote. A unique violation means another instance,
    // which read the same last occurrence, recorded some of the same ones and committed: they stay its, and the rest are read again and
    // written. Each round finds at least one more recorded, so the loop ends.
    private async Task<int> RecordSkippedBatchAsync(string jobName, DateTimeOffset[] instants, DateTimeOffset now, CancellationToken ct)
    {
        while (true)
        {
            var recorded = await db.Set<CronOccurrenceRow>().AsNoTracking()
                .Where(row => row.JobName == jobName && instants.Contains(row.ScheduledFor))
                .Select(row => row.ScheduledFor)
                .ToListAsync(ct)
                .ConfigureAwait(false);
            CronOccurrenceRow[] rows = [.. instants.Except(recorded).Select(instant => new CronOccurrenceRow
            {
                JobName = jobName, ScheduledFor = instant, Status = "skipped", CreatedAt = now,
            })];
            if (rows.Length == 0 || await WriteAsync(rows, then: null, ct).ConfigureAwait(false))
            {
                return rows.Length;
            }
        }
    }

    // Inserts the occurrences and runs the further write in one transaction of the store's own. Returns false, with the transaction rolled
    // back, when an occurrence is already recorded.
    private Task<bool> WriteAsync(CronOccurrenceRow[] rows, Func<CancellationToken, Task>? then, CancellationToken ct)
        => InTransactionAsync(
            async (transaction, token) =>
            {
                db.Set<CronOccurrenceRow>().AddRange(rows);
                try
                {
                    await db.SaveChangesAsync(token).ConfigureAwait(false);
                }
                catch (DbUpdateException exception) when (exception.InnerException is DbException { SqlState: UniqueViolation })
                {
                    await transaction.RollbackAsync(token).ConfigureAwait(false);
                    return false;
                }
                finally
                {
                    foreach (var row in rows)
                    {
                        db.Entry(row).State = EntityState.Detached;
                    }
                }

                // A job row whose deduplication key an open job holds is not written: that job is the occurrence's work, and the occurrence
                // keeps no job id.
                if (then is not null)
                {
                    await then(token).ConfigureAwait(false);
                }

                await transaction.CommitAsync(token).ConfigureAwait(false);
                return true;
            },
            ct);

    // Runs the work in a transaction of the store's own, which the work commits, inside the context's execution strategy.
    private Task<T> InTransactionAsync<T>(Func<IDbContextTransaction, CancellationToken, Task<T>> work, CancellationToken ct)
        => db.Database.CreateExecutionStrategy().ExecuteAsync(
            async token =>
            {
                var transaction = await db.Database.BeginTransactionAsync(token).ConfigureAwait(false);
                await using (transaction.ConfigureAwait(false))
                {
                    return await work(transaction, token).ConfigureAwait(false);
                }
            },
            ct);

    // The occurrence just written, by its key.
    private IQueryable<CronOccurrenceRow> Recorded(CronOccurrenceRow occurrence)
        => db.Set<CronOccurrenceRow>().Where(row => row.JobName == occurrence.JobName && row.ScheduledFor == occurrence.ScheduledFor);

    // The initiator is written <kind>:<id>, as EfJobStore writes it.
    private static string Kind(PrincipalKind kind) => kind switch
    {
        PrincipalKind.User => "user",
        PrincipalKind.Service => "service",
        PrincipalKind.System => "system",
        _ => "anonymous",
    };
}
