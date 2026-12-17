using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Infrastructure.Jobs;

namespace YAF.Persistence.EfCore.Jobs;

/// <summary>
/// Writes <c>yaf_jobs</c> through the unit-of-work context (<c>07</c> §1; plan 0032, "How a row is written"). A scheduled job's row is written
/// at once by the provider's <see cref="IJobStatements.TryInsert"/> in the transaction of the unit of work open on the context, so it
/// commits with the change, a rollback leaves none, and a retried attempt, whose transaction is a new one, writes it once. The handler's
/// tracked changes are not flushed. A claim is the provider's <see cref="IJobStatements.ClaimAsync"/>; settling, measuring and purging are in
/// <c>EfJobStore.Settling.cs</c>. Outside an elevation every member reaches only the context's tenants, and a claim none (plan 0032, "What
/// isolates yaf_jobs"): with row-level security off that is the one layer left. The store counts the rows it wrote, in <see cref="Written"/>,
/// so that the unit of work wakes the runners after a commit that wrote one (plan 0032, T43): a job row is never tracked. A row is refused in
/// any other transaction than the unit of work's, such as a query transaction, which refuses every write.
/// </summary>
/// <param name="db">The unit-of-work context; it implements <see cref="IJobsDbContext"/>.</param>
/// <param name="statements">The provider's statements on the context.</param>
/// <param name="timeProvider">Gives the time a claim is due against, a job is completed and until when a claim is extended.</param>
internal sealed partial class EfJobStore(YafDbContext db, IJobStatements statements, TimeProvider timeProvider) : IJobStore
{
    /// <summary>
    /// The rows <see cref="TryAdd"/> wrote in this scope, committed or not; never reset, so a unit of work compares the count at the start of
    /// its attempt with the count at its commit.
    /// </summary>
    public int Written { get; private set; }

    public bool TryAdd(StoredJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (!db.InUnitOfWork)
        {
            throw new InvalidOperationException(
                $"No unit of work is active on {db.GetType().Name}: job {job.Name} is scheduled in the unit of work of a command, never in a query or outside one.");
        }

        if (!db.IsCrossTenant && (job.Tenant is not { } tenant || !JobRows.Tenants(db).Contains(tenant.Value)))
        {
            throw new InvalidOperationException(
                $"Job {job.Name} is scheduled for a tenant this scope may not reach: outside an elevation a job runs in one of the scope's tenants.");
        }

        var written = statements.TryInsert(new JobRow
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
        if (written)
        {
            Written++;
        }

        return written;
    }

    public async ValueTask<IReadOnlyList<StoredJob>> ClaimAsync(JobClaim claim, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(claim);

        // The runner claims inside its elevation; outside one the claim reads none, whatever the policy.
        if (!db.IsCrossTenant)
        {
            return [];
        }

        var rows = await statements.ClaimAsync(claim, timeProvider.GetUtcNow(), ct).ConfigureAwait(false);
        return [.. rows.Select(Stored)];
    }

    private static StoredJob Stored(JobRow row) => new(JobId.From(row.Id), row.Tenant is { } tenant ? TenantId.From(tenant) : null, row.Name,
        row.Queue, row.Payload, CorrelationId.From(row.CorrelationId), row.MaxAttempts, row.CreatedAt)
    {
        Initiator = Initiator(row.Initiator),
        TraceParent = row.TraceParent,
        DeduplicationKey = row.DeduplicationKey,
        Timeout = row.Timeout,
        NotBefore = row.NotBefore,
        Attempts = row.Attempts,
        ClaimedBy = row.ClaimedBy,
        ClaimNumber = row.ClaimNumber,
    };

    // Reads <kind>:<id> back, as TryAdd writes it.
    private static PrincipalRef? Initiator(string? value)
    {
        if (value is null)
        {
            return null;
        }

        var separator = value.IndexOf(':', StringComparison.Ordinal);
        var kind = value[..separator] switch
        {
            "user" => PrincipalKind.User,
            "service" => PrincipalKind.Service,
            "system" => PrincipalKind.System,
            _ => PrincipalKind.Anonymous,
        };
        return new PrincipalRef(kind, UserId.From(Guid.Parse(value[(separator + 1)..])));
    }

    // The initiator is written <kind>:<id>, as the audit trail writes a principal.
    private static string Kind(PrincipalKind kind) => kind switch
    {
        PrincipalKind.User => "user",
        PrincipalKind.Service => "service",
        PrincipalKind.System => "system",
        _ => "anonymous",
    };
}
