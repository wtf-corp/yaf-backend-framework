using System.ComponentModel.DataAnnotations;
using YAF.Core.Messaging;

namespace YAF.Infrastructure.Messaging.Outbox;

/// <summary>
/// The settings of the transactional outbox and its relay, bound from the section <c>Outbox</c> when a host calls <c>AddYafMessaging</c>
/// (<c>10</c> §2; <c>06</c> §3.1). A value outside its range fails startup.
/// </summary>
public sealed class OutboxOptions
{
    /// <summary>
    /// Gets or sets how long the relay waits between two polls when nothing wakes it sooner (key <c>Outbox:PollInterval</c>). The default is
    /// 2 seconds; a positive time span of at most 49.17:02:47.
    /// </summary>
    [Range(typeof(TimeSpan), "00:00:00.001", "49.17:02:47")]
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>Gets or sets how many rows the relay claims at a time (key <c>Outbox:BatchSize</c>). The default is 100; at least 1.</summary>
    [Range(1, int.MaxValue)]
    public int BatchSize { get; set; } = 100;

    /// <summary>Gets or sets after how many failed attempts a row is parked (key <c>Outbox:MaxAttempts</c>). The default is 20; at least 1.</summary>
    [Range(1, int.MaxValue)]
    public int MaxAttempts { get; set; } = 20;

    /// <summary>
    /// Gets or sets how long a relay instance holds the rows it claimed before another may claim them (key <c>Outbox:ClaimDuration</c>). The
    /// default is 1 minute; a positive time span of at most 49.17:02:47.
    /// </summary>
    [Range(typeof(TimeSpan), "00:00:00.001", "49.17:02:47")]
    public TimeSpan ClaimDuration { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>
    /// Gets or sets how old the oldest unpublished row may be before readiness reports degraded (key <c>Outbox:LagThreshold</c>). The default
    /// is 1 minute; a positive time span of at most 49.17:02:47.
    /// </summary>
    [Range(typeof(TimeSpan), "00:00:00.001", "49.17:02:47")]
    public TimeSpan LagThreshold { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>Gets or sets how long a published row is kept (key <c>Outbox:Retention</c>). The default is 7 days; a positive time span.</summary>
    [Range(typeof(TimeSpan), "00:00:00.001", "10675199.02:48:05.4775807")]
    public TimeSpan Retention { get; set; } = TimeSpan.FromDays(7);

    /// <summary>
    /// Gets what a parked row does to the later rows of its partition key (keys <c>Outbox:OnParked:&lt;name&gt;</c>, one per event type),
    /// overriding the event type's <c>[IntegrationEvent]</c>: <c>Block</c> or <c>SkipAndContinue</c>.
    /// </summary>
    [DefinedOnParkedValues]
    public IDictionary<string, OnParked> OnParked { get; } = new Dictionary<string, OnParked>(StringComparer.Ordinal);
}
