namespace YAF.Infrastructure.Messaging.Transports;

/// <summary>
/// What <see cref="IMessageTransport.EnsureTopologyAsync"/> does with the topics and queues the host needs (06 §6). <c>Messaging:Topology</c>
/// defaults to <see cref="Provision"/> in every environment (ADR-0046); <see cref="Validate"/> is only the enum's zero value.
/// </summary>
public enum TopologyMode
{
    /// <summary>Reports what is missing, so that the host fails at startup when something is. An opt-in for a broker managed elsewhere.</summary>
    Validate,

    /// <summary>Creates what is missing. The default of <c>Messaging:Topology</c>.</summary>
    Provision,

    /// <summary>Neither checks nor creates anything.</summary>
    None,
}
