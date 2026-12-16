using YAF.Application.Context;
using YAF.Infrastructure.Jobs;

namespace YAF.Persistence.EfCore.Jobs;

/// <summary>
/// Writes <c>yaf_jobs</c> through the unit-of-work context (<c>07</c> §1; plan 0032, "How a row is written"). A scheduled job's row is written
/// at once by the provider's <see cref="IJobStatements.TryInsert"/> in the transaction of the unit of work open on the context, so it
/// commits with the change, a rollback leaves none, and a retried attempt, whose transaction is a new one, writes it once. The handler's
/// tracked changes are not flushed. Settling, measuring and purging are in <c>EfJobStore.Settling.cs</c>; claiming is not supported yet: no
/// host runs a runner on this store. Outside an elevation every member reaches only the context's tenants (plan 0032, "What isolates
/// yaf_jobs"): with row-level security off that is the one layer left.
/// </summary>
/// <param name="db">The unit-of-work context; it implements <see cref="IJobsDbContext"/>.</param>
/// <param name="statements">The provider's statements on the context.</param>
/// <param name="timeProvider">Gives the time a job is completed and until when a claim is extended.</param>
internal sealed partial class EfJobStore(YafDbContext db, IJobStatements statements, TimeProvider timeProvider) : IJobStore
{
    public bool TryAdd(StoredJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException(
                $"No unit of work is active on {db.GetType().Name}: job {job.Name} is scheduled in the unit of work of a command.");
        }

        if (!db.IsCrossTenant && (job.Tenant is not { } tenant || !Tenants().Contains(tenant.Value)))
        {
            throw new InvalidOperationException(
                $"Job {job.Name} is scheduled for a tenant this scope may not reach: outside an elevation a job runs in one of the scope's tenants.");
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

    // The initiator is written <kind>:<id>, as the audit trail writes a principal.
    private static string Kind(PrincipalKind kind) => kind switch
    {
        PrincipalKind.User => "user",
        PrincipalKind.Service => "service",
        PrincipalKind.System => "system",
        _ => "anonymous",
    };

    private static NotSupportedException NotYet() => new("The job store only adds rows so far; claiming comes with the runner.");
}
