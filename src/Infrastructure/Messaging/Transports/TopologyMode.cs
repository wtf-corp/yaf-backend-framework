namespace YAF.Infrastructure.Messaging.Transports;

/// <summary>
/// What <see cref="IMessageTransport.EnsureTopologyAsync"/> does with the topics and queues the host needs (06 §6). The default value is
/// <see cref="Validate"/>, so a transport creates nothing on the broker unless it is told to.
/// </summary>
public enum TopologyMode
{
    /// <summary>Reports what is missing, so that the host fails at startup when something is. The default outside Development.</summary>
    Validate,

    /// <summary>Creates what is missing. For Development and tests.</summary>
    Provision,

    /// <summary>Neither checks nor creates anything.</summary>
    None,
}
