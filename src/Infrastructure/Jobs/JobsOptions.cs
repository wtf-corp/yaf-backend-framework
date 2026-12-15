using System.ComponentModel.DataAnnotations;

namespace YAF.Infrastructure.Jobs;

/// <summary>
/// The settings of the job runner, bound from the section <c>Jobs</c> (<c>10</c> §2; <c>07</c> §1.1). They are fixed for the process; a value
/// outside its range fails startup.
/// </summary>
public sealed class JobsOptions
{
    /// <summary>
    /// Gets or sets how long a runner waits between two polls when nothing wakes it sooner (key <c>Jobs:PollInterval</c>). The default is
    /// 2 seconds; a positive time span of at most 49.17:02:47.
    /// </summary>
    [Range(typeof(TimeSpan), "00:00:00.001", "49.17:02:47")]
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>Gets or sets how many due jobs a runner claims at a time (key <c>Jobs:BatchSize</c>). The default is 20; at least 1.</summary>
    [Range(1, int.MaxValue)]
    public int BatchSize { get; set; } = 20;

    /// <summary>
    /// Gets or sets how long a runner holds a job it claimed before another may claim it, extended while the handler runs (key
    /// <c>Jobs:ClaimDuration</c>). The default is 1 minute; a positive time span of at most 49.17:02:47.
    /// </summary>
    [Range(typeof(TimeSpan), "00:00:00.001", "49.17:02:47")]
    public TimeSpan ClaimDuration { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>Gets or sets after how many failed attempts a job is parked (key <c>Jobs:MaxAttempts</c>). The default is 10; at least 1.</summary>
    [Range(1, int.MaxValue)]
    public int MaxAttempts { get; set; } = 10;

    /// <summary>Gets or sets how long a finished job is kept (key <c>Jobs:Retention</c>). The default is 3 days; a positive time span.</summary>
    [Range(typeof(TimeSpan), "00:00:00.001", "10675199.02:48:05.4775807")]
    public TimeSpan Retention { get; set; } = TimeSpan.FromDays(3);

    /// <summary>
    /// Gets or sets how long the oldest due job may wait before readiness reports degraded (key <c>Jobs:LagThreshold</c>). The default is
    /// 1 minute; a positive time span of at most 49.17:02:47.
    /// </summary>
    [Range(typeof(TimeSpan), "00:00:00.001", "49.17:02:47")]
    public TimeSpan LagThreshold { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>
    /// Gets the queues the host runs, by name (keys <c>Jobs:Queues:&lt;name&gt;</c>). It always holds <c>default</c>, <c>cron</c> and
    /// <c>maintenance</c>; a further queue runs when it is configured here.
    /// </summary>
    [ValidQueues]
    public IDictionary<string, JobQueueOptions> Queues { get; } = new Dictionary<string, JobQueueOptions>(StringComparer.Ordinal)
    {
        ["default"] = new(),
        ["cron"] = new(),
        ["maintenance"] = new(),
    };
}
