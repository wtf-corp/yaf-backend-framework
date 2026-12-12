using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Options;

namespace YAF.Messaging.RabbitMq;

/// <summary>
/// The settings of the RabbitMQ transport, bound from the section <c>Messaging:RabbitMq</c> when a host registers the transport (<c>10</c> §2;
/// <c>06</c> §6.1). A value outside its range fails startup. When <c>Messaging:Transport</c> is <c>RabbitMq</c>, the start also fails outside
/// a migrator host when <c>ConnectionStrings:&lt;ConnectionName&gt;</c> is not set or not an AMQP URI, when it is not <c>amqps://</c> outside
/// Development, and when <c>Inbox:Retention</c> is not longer than <see cref="MaxDeliveries"/> × <see cref="RetryDelay"/>.
/// </summary>
public sealed class RabbitMqTransportOptions
{
    /// <summary>
    /// Gets or sets the name of the connection string that holds the broker's AMQP URI, <c>ConnectionStrings:&lt;name&gt;</c> (key
    /// <c>Messaging:RabbitMq:ConnectionName</c>). The default is <c>rabbit</c>; not empty.
    /// </summary>
    [Required]
    public string ConnectionName { get; set; } = "rabbit";

    /// <summary>
    /// Gets or sets after how many deliveries the transport dead-letters a message (key <c>Messaging:RabbitMq:MaxDeliveries</c>). The default is
    /// 10; at least 1.
    /// </summary>
    [Range(1, int.MaxValue)]
    public int MaxDeliveries { get; set; } = 10;

    /// <summary>
    /// Gets or sets how long the transport waits before it hands a message whose handler asked for a retry to the handler again (key
    /// <c>Messaging:RabbitMq:RetryDelay</c>). The default is 5 seconds; a positive time span of at most 49.17:02:47.
    /// </summary>
    [Range(typeof(TimeSpan), "00:00:00.001", "49.17:02:47")]
    public TimeSpan RetryDelay { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Gets or sets the largest message, in bytes, the transport publishes; a larger one fails its publish (key
    /// <c>Messaging:RabbitMq:MaxMessageBytes</c>). The default is 16 777 216 (16 MiB), RabbitMQ 4's default <c>max_message_size</c>; at
    /// least 1.
    /// </summary>
    [Range(1, int.MaxValue)]
    public int MaxMessageBytes { get; set; } = 16_777_216;
}

// The generated validator that AddYafOptions requires: the connection name and the ranges, in every host.
[OptionsValidator]
internal sealed partial class RabbitMqTransportOptionsValidator : IValidateOptions<RabbitMqTransportOptions>;
