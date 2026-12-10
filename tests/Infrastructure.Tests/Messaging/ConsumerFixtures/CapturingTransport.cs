using Microsoft.Extensions.Diagnostics.HealthChecks;
using YAF.Infrastructure.Messaging.Transports;

namespace Infrastructure.Tests.Messaging.ConsumerFixtures;

// A transport that keeps what the consumer runtime subscribed with, so that a test hands a message to the runtime and reads its settlement.
internal sealed class CapturingTransport : IMessageTransport
{
    public const string Key = "Capturing";

    private readonly List<(SubscriptionSpec Spec, MessageHandler Handler)> _subscriptions = [];

    public string Name => "capturing";

    public TransportCapabilities Capabilities => TransportCapabilities.DeadLetter;

    public IReadOnlyList<SubscriptionSpec> Specs => [.. _subscriptions.Select(subscription => subscription.Spec)];

    public ValueTask PublishAsync(OutgoingMessage message, CancellationToken ct) => throw new NotSupportedException();

    public ValueTask PublishBatchAsync(IReadOnlyList<OutgoingMessage> messages, CancellationToken ct) => throw new NotSupportedException();

    public IAsyncDisposable Subscribe(SubscriptionSpec spec, MessageHandler onMessage)
    {
        _subscriptions.Add((spec, onMessage));
        return new Unsubscribe();
    }

    public ValueTask<TopologyReport> EnsureTopologyAsync(TopologyMode mode, CancellationToken ct) => ValueTask.FromResult(new TopologyReport([]));

    public ValueTask<HealthCheckResult> CheckHealthAsync(CancellationToken ct) => ValueTask.FromResult(HealthCheckResult.Healthy());

    public ValueTask<Settlement> DeliverAsync(IncomingMessage message, CancellationToken ct) => _subscriptions.Single().Handler(message, ct);

    private sealed class Unsubscribe : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
