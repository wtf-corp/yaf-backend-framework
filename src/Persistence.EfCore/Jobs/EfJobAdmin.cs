using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query;
using YAF.Application.Jobs;
using YAF.Core.Ids;
using YAF.Core.Results;

namespace YAF.Persistence.EfCore.Jobs;

/// <summary>
/// Lists, requeues and cancels rows of <c>yaf_jobs</c> for an operator (<c>07</c> §1.1; plan 0032, T48, decision log). Outside an elevation
/// every statement names the context's tenants, also the ones by id, and never reaches a row without a tenant: with row-level security off
/// that predicate is the one layer left (plan 0032, "What isolates yaf_jobs"). A row it cannot reach is not found. Each change is one
/// conditional statement, in the transaction open on the context or else in one of its own, so that a row changed by someone else meanwhile
/// is refused. A list never reads the payload.
/// </summary>
/// <param name="db">The scope's context; it implements <see cref="IJobsDbContext"/>.</param>
/// <param name="timeProvider">Gives the time a job is requeued for or cancelled at.</param>
internal sealed class EfJobAdmin(YafDbContext db, TimeProvider timeProvider) : IJobAdmin
{
    // The length of last_error, which holds the reason of a cancellation.
    private const int ReasonMaxLength = 1000;

    // SQLSTATE of a unique violation (PostgreSQL unique_violation).
    private const string UniqueViolation = "23505";

    public async ValueTask<IReadOnlyList<JobInfo>> ListAsync(JobStatus? status, int limit, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        var rows = Rows().AsNoTracking();
        if (status is { } wanted)
        {
            var state = State(wanted);
            rows = rows.Where(row => row.Status == state);
        }

        var jobs = await rows.OrderBy(row => row.CreatedAt).ThenBy(row => row.Id).Take(limit)
            .Select(row => new
            {
                row.Id, row.Tenant, row.Name, row.Queue, row.Status, row.Attempts, row.MaxAttempts, row.NotBefore, row.CreatedAt, row.CompletedAt,
                row.LastError,
            })
            .ToListAsync(ct)
            .ConfigureAwait(false);
        return [.. jobs.Select(job => new JobInfo(JobId.From(job.Id), job.Tenant is { } tenant ? TenantId.From(tenant) : null, job.Name, job.Queue,
            Status(job.Status), job.Attempts, job.MaxAttempts, job.NotBefore, job.CreatedAt, job.CompletedAt, job.LastError))];
    }

    public async ValueTask<Result> RequeueAsync(JobId jobId, CancellationToken ct)
    {
        var id = jobId.Value;
        var row = await Rows().AsNoTracking().Where(r => r.Id == id).Select(r => new { r.Status }).SingleOrDefaultAsync(ct).ConfigureAwait(false);
        if (row is null)
        {
            return JobErrors.NotFound.ToError();
        }

        if (row.Status != "parked")
        {
            return JobErrors.NotParked.ToError();
        }

        // The row returns to pending only while no open row of its tenant and name holds its key, which the unique index would refuse.
        var now = timeProvider.GetUtcNow();
        var open = Rows().Where(other => other.Status == "pending" || other.Status == "running");
        int changed;
        try
        {
            changed = await WriteAsync(
                token => Rows()
                    .Where(r => r.Id == id && r.Status == "parked")
                    .Where(r => r.DeduplicationKey == null
                        || !open.Any(other => other.Tenant == r.Tenant && other.Name == r.Name && other.DeduplicationKey == r.DeduplicationKey))
                    .ExecuteUpdateAsync(
                        setters => Unclaim(setters.SetProperty(r => r.Status, "pending").SetProperty(r => r.Attempts, 0).SetProperty(r => r.NotBefore, now)
                            .SetProperty(r => r.CompletedAt, (DateTimeOffset?)null)),
                        token),
                ct).ConfigureAwait(false);
        }
        catch (DbException exception) when (exception.SqlState == UniqueViolation)
        {
            // A requeue of another row of the key, not yet committed when this statement read, took the key first. The transaction is
            // aborted now, so nothing more is read in it; a caller's unit of work rolls back on the error.
            return JobErrors.DuplicateOpen.ToError();
        }

        if (changed == 1)
        {
            return Result.Success();
        }

        var parked = await Rows().AnyAsync(r => r.Id == id && r.Status == "parked", ct).ConfigureAwait(false);
        return (parked ? JobErrors.DuplicateOpen : JobErrors.NotParked).ToError();
    }

    public async ValueTask<Result> CancelAsync(JobId jobId, string reason, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        var id = jobId.Value;
        var lastError = reason.Length > ReasonMaxLength ? reason[..CutAt(reason)] : reason;
        DateTimeOffset? now = timeProvider.GetUtcNow();
        var changed = await WriteAsync(
            token => Rows()
                .Where(r => r.Id == id && (r.Status == "pending" || r.Status == "parked"))
                .ExecuteUpdateAsync(
                    setters => Unclaim(setters.SetProperty(r => r.Status, "failed").SetProperty(r => r.LastError, lastError)
                        .SetProperty(r => r.CompletedAt, now)),
                    token),
            ct).ConfigureAwait(false);
        if (changed == 1)
        {
            return Result.Success();
        }

        var found = await Rows().AnyAsync(r => r.Id == id, ct).ConfigureAwait(false);
        return (found ? JobErrors.NotOpen : JobErrors.NotFound).ToError();
    }

    // The rows of yaf_jobs the scope may reach: every row inside an elevation, outside one the rows of the context's tenants
    // (tenant_id = ANY(...)), never a row without a tenant. As EfJobStore reads them.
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

    // Where a reason longer than last_error is cut: at its length, or one before when that would split a surrogate pair.
    private static int CutAt(string reason) => char.IsHighSurrogate(reason[ReasonMaxLength - 1]) ? ReasonMaxLength - 1 : ReasonMaxLength;

    private static void Unclaim(UpdateSettersBuilder<JobRow> setters)
        => setters.SetProperty(r => r.ClaimedBy, (string?)null).SetProperty(r => r.ClaimedUntil, (DateTimeOffset?)null);

    private static string State(JobStatus status) => status switch
    {
        JobStatus.Pending => "pending",
        JobStatus.Running => "running",
        JobStatus.Succeeded => "succeeded",
        JobStatus.Failed => "failed",
        JobStatus.Parked => "parked",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Not a job status."),
    };

    private static JobStatus Status(string state) => state switch
    {
        "pending" => JobStatus.Pending,
        "running" => JobStatus.Running,
        "succeeded" => JobStatus.Succeeded,
        "failed" => JobStatus.Failed,
        "parked" => JobStatus.Parked,
        _ => throw new InvalidOperationException($"yaf_jobs holds a row in the unknown status {state}."),
    };

    // One write in the transaction open on the context, or in one of its own inside the context's execution strategy.
    private async Task<int> WriteAsync(Func<CancellationToken, Task<int>> write, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is not null)
        {
            return await write(ct).ConfigureAwait(false);
        }

        return await db.Database.CreateExecutionStrategy().ExecuteAsync(
            async token =>
            {
                var transaction = await db.Database.BeginTransactionAsync(token).ConfigureAwait(false);
                await using (transaction.ConfigureAwait(false))
                {
                    var changed = await write(token).ConfigureAwait(false);
                    await transaction.CommitAsync(token).ConfigureAwait(false);
                    return changed;
                }
            },
            ct).ConfigureAwait(false);
    }
}
