using System.ComponentModel.DataAnnotations;

namespace YAF.Infrastructure.Messaging.Consuming;

/// <summary>The settings of the inbox, bound from the section <c>Inbox</c> when a host calls <c>AddYafMessaging</c> (<c>10</c> §2; <c>06</c> §4).</summary>
public sealed class InboxOptions
{
    /// <summary>
    /// Gets or sets how long the record of a handled message is kept (key <c>Inbox:Retention</c>); longer than the broker's longest
    /// redelivery horizon. The default is 14 days; a positive time span.
    /// </summary>
    [Range(typeof(TimeSpan), "00:00:00.001", "10675199.02:48:05.4775807")]
    public TimeSpan Retention { get; set; } = TimeSpan.FromDays(14);

    /// <summary>
    /// Gets or sets after how many deliveries a message is dead-lettered in the database, on a transport without dead letters of its own
    /// (key <c>Inbox:MaxDeliveries</c>). The default is 10; at least 1.
    /// </summary>
    [Range(1, int.MaxValue)]
    public int MaxDeliveries { get; set; } = 10;
}
