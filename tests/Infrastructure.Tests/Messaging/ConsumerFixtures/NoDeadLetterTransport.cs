using Microsoft.Extensions.Diagnostics.HealthChecks;
using YAF.Infrastructure.Messaging.Transports;

namespace Infrastructure.Tests.Messaging.ConsumerFixtures;

// A transport without the DeadLetter capability (06 §6), over the capturing transport, so that the runtime keeps its dead letters itself.
internal sealed class NoDeadLetterTransport(CapturingTransport inner) : IMessageTransport
{
    public string Name => "no-dead-letter";

    public TransportCapabilities Capabilities => TransportCapabilities.None;

    public ValueTask PublishAsync(OutgoingMessage message, CancellationToken ct) => inner.PublishAsync(message, ct);

    public ValueTask PublishBatchAsync(IReadOnlyList<OutgoingMessage> messages, CancellationToken ct) => inner.PublishBatchAsync(messages, ct);

    public IAsyncDisposable Subscribe(SubscriptionSpec spec, MessageHandler onMessage) => inner.Subscribe(spec, onMessage);

    public ValueTask<TopologyReport> EnsureTopologyAsync(TopologyMode mode, CancellationToken ct) => inner.EnsureTopologyAsync(mode, ct);

    public ValueTask<HealthCheckResult> CheckHealthAsync(CancellationToken ct) => inner.CheckHealthAsync(ct);
}
