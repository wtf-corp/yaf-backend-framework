using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query;
using YAF.Application.Jobs;
using YAF.Infrastructure.Jobs;

namespace YAF.Persistence.EfCore.Jobs;

// Settling, measuring and purging of yaf_jobs (07 §1.1; plan 0032, "How a row is written", "What isolates yaf_jobs"; T41). Each is one
// ExecuteUpdate, ExecuteDelete or query, so nothing is tracked or flushed. A call that takes a claimed job changes its row only while it is
// running with the job's holder and claim number, so a runner that lost its claim changes nothing. Outside an elevation every statement also
// names the context's tenants, also by id. Complete runs in the caller's unit of work; every other write runs in a transaction of its own.
internal sealed partial class EfJobStore
{
    public bool Complete(StoredJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException(
                $"No unit of work is active on {db.GetType().Name}: job {job.Name} is completed in the unit of work of its handler.");
        }

        var now = timeProvider.GetUtcNow();
        return Claimed(job).ExecuteUpdate(setters => Succeed(setters, now)) == 1;
    }

    public async ValueTask<bool> CompleteAsync(StoredJob job, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(job);
        var now = timeProvider.GetUtcNow();
        return await WriteAsync(token => Claimed(job).ExecuteUpdateAsync(setters => Succeed(setters, now), token), ct).ConfigureAwait(false) == 1;
    }

    public async ValueTask<bool> RecordFailureAsync(StoredJob job, JobStatus status, int attempts, DateTimeOffset notBefore, string lastError,
                                                    CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(lastError);
        var state = status switch
        {
            JobStatus.Pending => "pending",
            JobStatus.Parked => "parked",
            JobStatus.Failed => "failed",
            _ => throw new ArgumentOutOfRangeException(nameof(status), status, "A failed attempt leaves a job pending, parked or failed."),
        };
        var now = timeProvider.GetUtcNow();
        return await WriteAsync(token => Claimed(job).ExecuteUpdateAsync(
            setters =>
            {
                Unclaim(setters.SetProperty(r => r.Status, state).SetProperty(r => r.Attempts, attempts).SetProperty(r => r.LastError, lastError));
                if (status == JobStatus.Pending)
                {
                    setters.SetProperty(r => r.NotBefore, notBefore.ToUniversalTime());
                }
                else
                {
                    setters.SetProperty(r => r.CompletedAt, now);
                }
            },
            token), ct).ConfigureAwait(false) == 1;
    }

    public async ValueTask<bool> RescheduleAsync(StoredJob job, DateTimeOffset notBefore, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(job);
        var at = notBefore.ToUniversalTime();
        return await WriteAsync(token => Claimed(job).ExecuteUpdateAsync(
            setters => Unclaim(setters.SetProperty(r => r.Status, "pending").SetProperty(r => r.NotBefore, at)), token), ct).ConfigureAwait(false) == 1;
    }

    public async ValueTask ExtendClaimsAsync(IReadOnlyCollection<StoredJob> jobs, TimeSpan duration, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        var until = timeProvider.GetUtcNow() + duration;
        await WriteEachAsync(jobs, (job, token) => Claimed(job).ExecuteUpdateAsync(
            setters => setters.SetProperty(r => r.ClaimedUntil, until), token), ct).ConfigureAwait(false);
    }

    public async ValueTask ReleaseClaimsAsync(IReadOnlyCollection<StoredJob> jobs, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        await WriteEachAsync(jobs, (job, token) => Claimed(job).ExecuteUpdateAsync(
            setters => Unclaim(setters.SetProperty(r => r.Status, "pending")), token), ct).ConfigureAwait(false);
    }

    public async ValueTask<JobBacklog> MeasureAsync(string queue, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrEmpty(queue);
        var now = timeProvider.GetUtcNow();
        var backlog = await Rows().AsNoTracking()
            .Where(row => row.Queue == queue && (row.Status == "pending" || row.Status == "parked"))
            .GroupBy(_ => 1)
            .Select(rows => new
            {
                Pending = rows.Count(row => row.Status == "pending"),
                Parked = rows.Count(row => row.Status == "parked"),
                OldestDueAt = rows.Min(row => row.Status == "pending" && row.NotBefore <= now ? (DateTimeOffset?)row.NotBefore : null),
            })
            .SingleOrDefaultAsync(ct)
            .ConfigureAwait(false);
        return backlog is null ? new JobBacklog(0, 0, null) : new JobBacklog(backlog.Pending, backlog.Parked, backlog.OldestDueAt);
    }

    public async ValueTask<int> PurgeAsync(DateTimeOffset before, CancellationToken ct)
    {
        var at = before.ToUniversalTime();
        return await WriteAsync(token => Rows()
            .Where(row => (row.Status == "succeeded" || row.Status == "failed") && row.CompletedAt < at)
            .ExecuteDeleteAsync(token), ct).ConfigureAwait(false);
    }

    // The rows of yaf_jobs the scope may reach: every row inside an elevation, outside one the rows of the context's tenants
    // (tenant_id = ANY(...)), never a row without a tenant.
    private IQueryable<JobRow> Rows()
    {
        if (db.IsCrossTenant)
        {
            return db.Set<JobRow>();
        }

        var tenants = Tenants();
        return db.Set<JobRow>().Where(row => row.Tenant != null && tenants.Contains(row.Tenant.Value));
    }

    private Guid[] Tenants() => db.CurrentTenantId is { } current ? [current, .. db.AdditionalTenantIds] : db.AdditionalTenantIds;

    // The job's row while it is running under the claim the job was returned with.
    private IQueryable<JobRow> Claimed(StoredJob job)
    {
        var id = job.Id.Value;
        var holder = job.ClaimedBy;
        var claimNumber = job.ClaimNumber;
        return Rows().Where(row => row.Id == id && row.Status == "running" && row.ClaimedBy == holder && row.ClaimNumber == claimNumber);
    }

    private static void Succeed(UpdateSettersBuilder<JobRow> setters, DateTimeOffset now)
        => Unclaim(setters.SetProperty(r => r.Status, "succeeded").SetProperty(r => r.CompletedAt, now));

    private static void Unclaim(UpdateSettersBuilder<JobRow> setters)
        => setters.SetProperty(r => r.ClaimedBy, (string?)null).SetProperty(r => r.ClaimedUntil, (DateTimeOffset?)null);

    // One write of the runner, in a transaction of its own inside the context's execution strategy; returns the rows it changed.
    private Task<int> WriteAsync(Func<CancellationToken, Task<int>> write, CancellationToken ct)
        => db.Database.CreateExecutionStrategy().ExecuteAsync(
            async token =>
            {
                var transaction = await db.Database.BeginTransactionAsync(token).ConfigureAwait(false);
                await using (transaction.ConfigureAwait(false))
                {
                    var rows = await write(token).ConfigureAwait(false);
                    await transaction.CommitAsync(token).ConfigureAwait(false);
                    return rows;
                }
            },
            ct);

    // One statement per job, all in one transaction of the store's own.
    private Task<int> WriteEachAsync(IReadOnlyCollection<StoredJob> jobs, Func<StoredJob, CancellationToken, Task<int>> write, CancellationToken ct)
        => WriteAsync(
            async token =>
            {
                var rows = 0;
                foreach (var job in jobs)
                {
                    rows += await write(job, token).ConfigureAwait(false);
                }

                return rows;
            },
            ct);
}
