namespace YAF.Persistence.EfCore.Jobs;

/// <summary>
/// A row of <c>yaf_jobs</c> (<c>07</c> §1): one scheduled job, the context it was scheduled in and the state of its claim. Mapped for a
/// context that implements <see cref="IJobsDbContext"/>.
/// </summary>
/// <remarks>
/// A job may have no tenant, such as a cron occurrence, so the table is shared across tenants: no tenant filter reads it. The tenant of a
/// job that has one is the column <c>tenant_id</c>, which the policy <c>yaf_tenant</c> reads. The property is <see cref="Tenant"/>, not
/// <c>TenantId</c>, so that the isolation checks do not take the table for a tenant-owned one. A row is open while its
/// <see cref="Status"/> is <c>pending</c> or <c>running</c>. Strings are at most 200 characters unless their member says otherwise.
/// </remarks>
[SharedAcrossTenants("A job may have no tenant, such as a cron occurrence (07 §1; plan 0032 Q2, ADR-0047): the job stores, the only readers "
    + "of yaf_jobs, name the context's tenants in every statement outside an elevation, and the policy yaf_tenant reads tenant_id.")]
public sealed class JobRow
{
    /// <summary>Gets or sets the job's id (UUIDv7), the row's key (column <c>id</c>).</summary>
    public Guid Id { get; set; }

    /// <summary>Gets or sets the tenant the job runs in (column <c>tenant_id</c>); <see langword="null"/> for a job without one.</summary>
    public Guid? Tenant { get; set; }

    /// <summary>Gets or sets the job's name (column <c>name</c>).</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Gets or sets the queue the job runs on (column <c>queue</c>).</summary>
    public string Queue { get; set; } = string.Empty;

    /// <summary>Gets or sets the job as JSON (column <c>payload</c>, <c>jsonb</c>, at most 1 MiB), protected when it has classified members.</summary>
    public string Payload { get; set; } = "{}";

    /// <summary>Gets or sets who started the work that scheduled the job, for audit (column <c>initiator</c>); <see langword="null"/> for none.</summary>
    public string? Initiator { get; set; }

    /// <summary>Gets or sets the id of the flow of work that scheduled the job (column <c>correlation_id</c>).</summary>
    public Guid CorrelationId { get; set; }

    /// <summary>Gets or sets the W3C trace context of the scheduling (column <c>trace_parent</c>, at most 55 characters); <see langword="null"/> for none.</summary>
    public string? TraceParent { get; set; }

    /// <summary>Gets or sets the time before which the row is not claimed (column <c>not_before</c>).</summary>
    public DateTimeOffset NotBefore { get; set; }

    /// <summary>Gets or sets how many attempts have failed or lost their claim (column <c>attempts</c>).</summary>
    public int Attempts { get; set; }

    /// <summary>Gets or sets after how many attempts the job is parked (column <c>max_attempts</c>).</summary>
    public int MaxAttempts { get; set; }

    /// <summary>Gets or sets the number of the latest claim (column <c>claim_no</c>): 0 before the first, one more with every claim.</summary>
    public int ClaimNumber { get; set; }

    /// <summary>Gets or sets how long one attempt may run (column <c>timeout</c>, <c>interval</c>); <see langword="null"/> for no limit of its own.</summary>
    public TimeSpan? Timeout { get; set; }

    /// <summary>Gets or sets the holder of the claim, <c>job-runner:&lt;queue&gt;:&lt;instance&gt;</c> (column <c>claimed_by</c>).</summary>
    public string? ClaimedBy { get; set; }

    /// <summary>Gets or sets until when the claim holds (column <c>claimed_until</c>); <see langword="null"/> when the row is not claimed.</summary>
    public DateTimeOffset? ClaimedUntil { get; set; }

    /// <summary>Gets or sets the exception's type and error codes of the last failure (column <c>last_error</c>, at most 1 000 characters).</summary>
    public string? LastError { get; set; }

    /// <summary>Gets or sets the key that makes a second schedule a no-op while the row is open (column <c>dedup_key</c>).</summary>
    public string? DeduplicationKey { get; set; }

    /// <summary>Gets or sets when the job was scheduled (column <c>created_at</c>).</summary>
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>Gets or sets when the job succeeded, failed or was parked (column <c>completed_at</c>); <see langword="null"/> while open.</summary>
    public DateTimeOffset? CompletedAt { get; set; }

    /// <summary>Gets or sets the state: <c>pending</c>, <c>running</c>, <c>succeeded</c>, <c>failed</c> or <c>parked</c> (column <c>status</c>, 16 characters).</summary>
    public string Status { get; set; } = "pending";
}
