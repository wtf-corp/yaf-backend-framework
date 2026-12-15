using System.ComponentModel.DataAnnotations;

namespace YAF.Infrastructure.Jobs.Cron;

/// <summary>
/// The settings of the cron trigger, bound from the section <c>Cron</c> (<c>10</c> §2; <c>07</c> §3). They are reloadable: a changed value
/// holds from the next tick, and a reload that fails validation is rejected and the previous value stays. A value outside its range fails
/// startup.
/// </summary>
public sealed class CronOptions
{
    /// <summary>Gets or sets the IANA time zone the schedules are read in (key <c>Cron:TimeZone</c>). The default is <c>UTC</c>; a zone the host knows.</summary>
    [KnownTimeZone]
    public string TimeZone { get; set; } = "UTC";

    /// <summary>
    /// Gets or sets how often each instance looks for due occurrences (key <c>Cron:TickInterval</c>). The default is 30 seconds; a positive
    /// time span of at most 49.17:02:47.
    /// </summary>
    [Range(typeof(TimeSpan), "00:00:00.001", "49.17:02:47")]
    public TimeSpan TickInterval { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Gets or sets how far back a missed occurrence is still triggered; older ones are recorded as skipped (key <c>Cron:CatchUpWindow</c>).
    /// The default is 1 hour; at least <c>Cron:TickInterval</c>.
    /// </summary>
    [Range(typeof(TimeSpan), "00:00:00.001", "10675199.02:48:05.4775807")]
    public TimeSpan CatchUpWindow { get; set; } = TimeSpan.FromHours(1);

    /// <summary>
    /// Gets the schedules of the cron jobs, by job name (keys <c>Cron:Jobs:&lt;name&gt;</c>): a cron expression, or a section with
    /// <c>Schedule</c> and <c>Enabled</c>. A job not listed runs on its default schedule.
    /// </summary>
    [ValidCronJobs]
    public IDictionary<string, CronJobOptions> Jobs { get; } = new Dictionary<string, CronJobOptions>(StringComparer.Ordinal);
}
