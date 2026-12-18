namespace YAF.Persistence.EfCore.Jobs;

/// <summary>
/// A row of <c>yaf_cron_occurrences</c> (<c>07</c> §3): one occurrence of a cron job, triggered or skipped. Mapped for a context that
/// implements <see cref="IJobsDbContext"/>.
/// </summary>
/// <remarks>
/// The key is <c>(job_name, scheduled_for)</c>, so of the instances that trigger one occurrence one wins. The table holds names and instants
/// and no tenant's data, so it is shared across tenants.
/// </remarks>
[SharedAcrossTenants("A cron job has no tenant (07 §3; plan 0032 Q2): the table holds job names and instants, no tenant's data.")]
public sealed class CronOccurrenceRow
{
    /// <summary>Gets or sets the cron job's name (column <c>job_name</c>, at most 200 characters).</summary>
    public string JobName { get; set; } = string.Empty;

    /// <summary>Gets or sets the occurrence, in UTC (column <c>scheduled_for</c>).</summary>
    public DateTimeOffset ScheduledFor { get; set; }

    /// <summary>Gets or sets what became of the occurrence: <c>triggered</c> or <c>skipped</c> (column <c>status</c>, at most 16 characters).</summary>
    public string Status { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the id of the job the occurrence triggered (column <c>job_id</c>); <see langword="null"/> for a skipped occurrence, and for
    /// a triggered one whose job row was not written because an open job held its deduplication key.
    /// </summary>
    public Guid? JobId { get; set; }

    /// <summary>Gets or sets when the occurrence was recorded (column <c>created_at</c>).</summary>
    public DateTimeOffset CreatedAt { get; set; }
}
