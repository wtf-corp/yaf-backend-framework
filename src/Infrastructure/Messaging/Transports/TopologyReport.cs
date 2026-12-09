namespace YAF.Infrastructure.Messaging.Transports;

/// <summary>
/// The result of <see cref="IMessageTransport.EnsureTopologyAsync"/>: the topics, queues and bindings the host needs and the broker does not
/// have. In <see cref="TopologyMode.Validate"/> a report that is not complete fails startup, naming them.
/// </summary>
public sealed class TopologyReport
{
    /// <summary>Creates a report.</summary>
    /// <param name="missing">The names of what is missing; empty when nothing is.</param>
    /// <exception cref="ArgumentNullException"><paramref name="missing"/> is <see langword="null"/>.</exception>
    public TopologyReport(IReadOnlyList<string> missing)
    {
        ArgumentNullException.ThrowIfNull(missing);
        Missing = missing;
    }

    /// <summary>Gets a value indicating whether nothing is missing.</summary>
    public bool IsComplete => Missing.Count == 0;

    /// <summary>Gets the names of the topics, queues and bindings that are missing.</summary>
    public IReadOnlyList<string> Missing { get; }
}
