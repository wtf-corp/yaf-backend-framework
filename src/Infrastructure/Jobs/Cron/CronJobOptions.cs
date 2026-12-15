namespace YAF.Infrastructure.Jobs.Cron;

/// <summary>
/// The schedule of one cron job, bound from <c>Cron:Jobs:&lt;name&gt;</c> (<c>07</c> §3): either a cron expression given as the key's value,
/// or a section with <c>Schedule</c> and <c>Enabled</c>.
/// </summary>
public sealed class CronJobOptions
{
    /// <summary>
    /// Gets or sets the cron expression, five or six fields (key <c>Cron:Jobs:&lt;name&gt;:Schedule</c>, or the value of
    /// <c>Cron:Jobs:&lt;name&gt;</c>). The default is none: the job's default schedule.
    /// </summary>
    public string? Schedule { get; set; }

    /// <summary>Gets or sets whether the job is triggered (key <c>Cron:Jobs:&lt;name&gt;:Enabled</c>). The default is <see langword="true"/>.</summary>
    public bool Enabled { get; set; } = true;
}
