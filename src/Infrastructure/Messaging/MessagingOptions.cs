using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Options;
using YAF.Infrastructure.Messaging.Transports;

namespace YAF.Infrastructure.Messaging;

/// <summary>
/// The settings of integration messaging, bound from the section <c>Messaging</c> when a host calls <c>AddYafMessaging</c> (<c>10</c> §2;
/// <c>06</c> §6, §7). A migrator host needs none of them; a value outside its range fails startup in every host.
/// </summary>
public sealed class MessagingOptions
{
    /// <summary>
    /// Required in every host that calls <c>AddYafMessaging</c>, except a migrator host. Gets or sets the name of the application (key
    /// <c>Messaging:App</c>), the first part of every topic name. There is no default.
    /// </summary>
    public string? App { get; set; }

    /// <summary>
    /// Required in every host that calls <c>AddYafMessaging</c>, except a migrator host. Gets or sets the name of this service (key
    /// <c>Messaging:Service</c>), which names its subscription queue. There is no default.
    /// </summary>
    public string? Service { get; set; }

    /// <summary>
    /// Required in every host that calls <c>AddYafMessaging</c>, except a migrator host. Gets or sets the key of the transport (key
    /// <c>Messaging:Transport</c>), such as <c>InMemory</c>. There is no default.
    /// </summary>
    public string? Transport { get; set; }

    /// <summary>
    /// Gets or sets what the transport does at startup with the topics and queues the host needs (key <c>Messaging:Topology</c>). The default
    /// is <see cref="TopologyMode.Provision"/> in every environment: a host creates what its contracts and handlers need, and needs nothing
    /// preconfigured. <see cref="TopologyMode.Validate"/> (fail the start when something is missing) and <see cref="TopologyMode.None"/> (ask
    /// the broker nothing) are for a broker managed elsewhere, or a service that may not create anything there.
    /// </summary>
    [EnumDataType(typeof(TopologyMode))]
    public TopologyMode Topology { get; set; } = TopologyMode.Provision;

    /// <summary>
    /// Gets or sets how long handlers in flight may run on once the host stops, before their messages are returned for redelivery (key
    /// <c>Messaging:ShutdownGrace</c>). The default is 20 seconds; a positive time span of at most 49.17:02:47.
    /// </summary>
    [Range(typeof(TimeSpan), "00:00:00.001", "49.17:02:47")]
    public TimeSpan ShutdownGrace { get; set; } = TimeSpan.FromSeconds(20);

    /// <summary>
    /// Gets or sets how many messages of one subscription are handled at the same time, one per partition key when they are ordered (key
    /// <c>Messaging:MaxConcurrency</c>). The default is 8; at least 1.
    /// </summary>
    [Range(1, int.MaxValue)]
    public int MaxConcurrency { get; set; } = 8;

    /// <summary>Gets the settings of the in-memory transport (section <c>Messaging:InMemory</c>).</summary>
    [ValidateObjectMembers]
    public InMemoryTransportOptions InMemory { get; } = new();
}

/// <summary>The settings of the in-memory transport, section <c>Messaging:InMemory</c> of <see cref="MessagingOptions"/>.</summary>
public sealed class InMemoryTransportOptions
{
    /// <summary>
    /// Gets or sets after how many deliveries the in-memory transport moves a message to its dead letters (key
    /// <c>Messaging:InMemory:MaxDeliveries</c>). The default is 5; at least 1.
    /// </summary>
    [Range(1, int.MaxValue)]
    public int MaxDeliveries { get; set; } = 5;
}
