namespace YAF.Infrastructure.Messaging.Transports;

/// <summary>
/// What a consuming service subscribes to through <see cref="IMessageTransport.Subscribe"/> (06 §6, topology model): its queue, the topics the
/// queue is bound to, the event types it takes, and how many messages it handles at once.
/// </summary>
public sealed class SubscriptionSpec
{
    /// <summary>Creates a subscription.</summary>
    /// <param name="queue">The name of the consuming service's queue or subscription.</param>
    /// <param name="topics">The topics the queue is bound to.</param>
    /// <param name="types">The wire names of the event types the service handles; a broker that can filter by <c>type</c> delivers only these.</param>
    /// <param name="maxConcurrency">How many messages are handled at once.</param>
    /// <param name="ordered">Whether messages of one partition key are handled one after another, in order. Messages of different keys are still
    /// handled up to <paramref name="maxConcurrency"/> at once.</param>
    /// <exception cref="ArgumentException"><paramref name="queue"/> is <see langword="null"/> or empty.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="topics"/> or <paramref name="types"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxConcurrency"/> is less than 1.</exception>
    public SubscriptionSpec(string queue, IReadOnlyList<string> topics, IReadOnlyList<string> types, int maxConcurrency, bool ordered)
    {
        ArgumentException.ThrowIfNullOrEmpty(queue);
        ArgumentNullException.ThrowIfNull(topics);
        ArgumentNullException.ThrowIfNull(types);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxConcurrency, 1);
        Queue = queue;
        Topics = topics;
        Types = types;
        MaxConcurrency = maxConcurrency;
        Ordered = ordered;
    }

    /// <summary>Gets the name of the consuming service's queue or subscription.</summary>
    public string Queue { get; }

    /// <summary>Gets the topics the queue is bound to.</summary>
    public IReadOnlyList<string> Topics { get; }

    /// <summary>Gets the wire names of the event types the service handles.</summary>
    public IReadOnlyList<string> Types { get; }

    /// <summary>Gets how many messages are handled at once.</summary>
    public int MaxConcurrency { get; }

    /// <summary>Gets a value indicating whether messages of one partition key are handled one after another, in order.</summary>
    public bool Ordered { get; }

    /// <summary>
    /// Gets what the transport does with the queue, its bindings and the topics they come from when it subscribes: create what is missing
    /// (<see cref="TopologyMode.Provision"/>, the default), fail when something is missing (<see cref="TopologyMode.Validate"/>), or ask the
    /// broker nothing (<see cref="TopologyMode.None"/>). The consumer runtime sets it from <c>Messaging:Topology</c>.
    /// </summary>
    public TopologyMode Topology { get; init; } = TopologyMode.Provision;
}
