using YAF.Application.Context;
using YAF.Application.Jobs;
using YAF.Infrastructure.Jobs;

namespace YAF.Persistence.EfCore.Jobs;

/// <summary>
/// Writes <c>yaf_jobs</c> through the unit-of-work context (<c>07</c> §1; plan 0032, "How a row is written"). A scheduled job's row is written
/// at once by the provider's <see cref="IJobStatements.TryInsert"/> in the transaction of the unit of work open on the context, so it
/// commits with the change, a rollback leaves none, and a retried attempt, whose transaction is a new one, writes it once. The handler's
/// tracked changes are not flushed. Settling, claiming, measuring and purging are not supported yet: no host runs a runner on this store.
/// </summary>
/// <param name="db">The unit-of-work context; it implements <see cref="IJobsDbContext"/>.</param>
/// <param name="statements">The provider's statements on the context.</param>
internal sealed class EfJobStore(YafDbContext db, IJobStatements statements) : IJobStore
{
    public bool TryAdd(StoredJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException(
                $"No unit of work is active on {db.GetType().Name}: job {job.Name} is scheduled in the unit of work of a command.");
        }

        return statements.TryInsert(new JobRow
        {
            Id = job.Id.Value,
            Tenant = job.Tenant?.Value,
            Name = job.Name,
            Queue = job.Queue,
            Payload = job.Payload,
            Initiator = job.Initiator is { } initiator ? $"{Kind(initiator.Kind)}:{initiator.Id.Value}" : null,
            CorrelationId = job.CorrelationId.Value,
            TraceParent = job.TraceParent,

            // The caller may give its own offset; the column stores UTC.
            NotBefore = job.NotBefore.ToUniversalTime(),
            Attempts = job.Attempts,
            MaxAttempts = job.MaxAttempts,
            Timeout = job.Timeout,
            DeduplicationKey = job.DeduplicationKey,
            CreatedAt = job.CreatedAt,
            Status = "pending",
        });
    }

    public ValueTask<IReadOnlyList<StoredJob>> ClaimAsync(JobClaim claim, CancellationToken ct) => throw NotYet();

    public bool Complete(StoredJob job) => throw NotYet();

    public ValueTask<bool> CompleteAsync(StoredJob job, CancellationToken ct) => throw NotYet();

    public ValueTask<bool> RecordFailureAsync(StoredJob job, JobStatus status, int attempts, DateTimeOffset notBefore, string lastError,
                                              CancellationToken ct) => throw NotYet();

    public ValueTask<bool> RescheduleAsync(StoredJob job, DateTimeOffset notBefore, CancellationToken ct) => throw NotYet();

    public ValueTask ExtendClaimsAsync(IReadOnlyCollection<StoredJob> jobs, TimeSpan duration, CancellationToken ct) => throw NotYet();

    public ValueTask ReleaseClaimsAsync(IReadOnlyCollection<StoredJob> jobs, CancellationToken ct) => throw NotYet();

    public ValueTask<JobBacklog> MeasureAsync(string queue, CancellationToken ct) => throw NotYet();

    public ValueTask<int> PurgeAsync(DateTimeOffset before, CancellationToken ct) => throw NotYet();

    // The initiator is written <kind>:<id>, as the audit trail writes a principal.
    private static string Kind(PrincipalKind kind) => kind switch
    {
        PrincipalKind.User => "user",
        PrincipalKind.Service => "service",
        PrincipalKind.System => "system",
        _ => "anonymous",
    };

    private static NotSupportedException NotYet() => new("The job store only adds rows so far; settling, claiming and purging come with the runner.");
}
