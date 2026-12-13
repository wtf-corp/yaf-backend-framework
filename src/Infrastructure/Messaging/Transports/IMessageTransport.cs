using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace YAF.Infrastructure.Messaging.Transports;

/// <summary>
/// The contract between YAF's messaging runtime and a broker (06 §6). The outbox relay publishes through it and the consumer runtime
/// subscribes through it; application code never uses it (<c>YAF6001</c>). A transport package registers its implementation under its name
/// with keyed DI, and its tests derive from the transport conformance suite (06 §6.2).
/// </summary>
public interface IMessageTransport
{
    /// <summary>Gets the name the transport is registered and configured under, such as <c>inmemory</c> or <c>rabbitmq</c>.</summary>
    string Name { get; }

    /// <summary>Gets what the transport does natively; the runtime adapts its behaviour to them.</summary>
    TransportCapabilities Capabilities { get; }

    /// <summary>Publishes one message.</summary>
    /// <param name="message">The message.</param>
    /// <param name="ct">Cancels the publication.</param>
    /// <returns>A task that completes when the broker has confirmed the message, and faults when it has not.</returns>
    ValueTask PublishAsync(OutgoingMessage message, CancellationToken ct);

    /// <summary>Publishes several messages, in one call to the broker when the transport has <see cref="TransportCapabilities.Batching"/>.</summary>
    /// <param name="messages">The messages.</param>
    /// <param name="ct">Cancels the publication.</param>
    /// <returns>A task that completes when the broker has confirmed every message, and faults when it has not.</returns>
    ValueTask PublishBatchAsync(IReadOnlyList<OutgoingMessage> messages, CancellationToken ct);

    /// <summary>Starts delivering the messages of a subscription to a handler. The transport owns polling and pushes each message.</summary>
    /// <remarks>
    /// The transport first creates or checks the queue, its dead letters, its topics and bindings, as <see cref="SubscriptionSpec.Topology"/>
    /// says. It returns once the subscription can receive, so a message published afterwards reaches the handler.
    /// </remarks>
    /// <param name="spec">The queue, topics, types and concurrency of the subscription.</param>
    /// <param name="onMessage">The handler; the transport settles each message as it answers.</param>
    /// <returns>A handle whose disposal stops the subscription once the messages in flight are settled.</returns>
    /// <exception cref="InvalidOperationException">The subscription cannot be opened, so the host's start fails; the message names why.</exception>
    IAsyncDisposable Subscribe(SubscriptionSpec spec, MessageHandler onMessage);

    /// <summary>Checks or creates the topics, queues and bindings the host needs, as <paramref name="mode"/> says.</summary>
    /// <param name="mode">Whether to validate, provision, or do nothing.</param>
    /// <param name="ct">Cancels the check.</param>
    /// <returns>What is missing after the call.</returns>
    ValueTask<TopologyReport> EnsureTopologyAsync(TopologyMode mode, CancellationToken ct);

    /// <summary>Checks that the broker is reachable.</summary>
    /// <param name="ct">Cancels the check.</param>
    /// <returns>The result for the host's readiness check.</returns>
    ValueTask<HealthCheckResult> CheckHealthAsync(CancellationToken ct);
}
