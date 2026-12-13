using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using YAF.Infrastructure.Messaging;
using YAF.Infrastructure.Messaging.Transports;

namespace YAF.Messaging.RabbitMq;

// The RabbitMQ transport (06 §6, §6.1; ADR-0044; plan 0028). T13: the connection, the host's exchange and health. The capabilities are those
// 06 §6.1 gives the column RabbitMQ: order per key by single active consumer, dead letters to <queue>.dead. Publishing (T14) and
// subscribing (T25) come with their tickets; until then they throw. Nothing registers the transport before T18.
internal sealed class RabbitMqTransport(RabbitMqConnection connection, IOptions<MessagingOptions> options) : IMessageTransport
{
    public string Name => "rabbitmq";

    public TransportCapabilities Capabilities => TransportCapabilities.Ordering | TransportCapabilities.DeadLetter;

    private string Exchange => $"{options.Value.App}.{options.Value.Service}.events";

    public ValueTask PublishAsync(OutgoingMessage message, CancellationToken ct) =>
        throw new NotSupportedException("The RabbitMQ transport does not publish yet.");

    public ValueTask PublishBatchAsync(IReadOnlyList<OutgoingMessage> messages, CancellationToken ct) =>
        throw new NotSupportedException("The RabbitMQ transport does not publish yet.");

    public IAsyncDisposable Subscribe(SubscriptionSpec spec, MessageHandler onMessage) =>
        throw new NotSupportedException("The RabbitMQ transport does not subscribe yet.");

    // The publishing side only: at a host's start the transport knows no subscription, and Subscribe sets up the consuming side (T25).
    public async ValueTask<TopologyReport> EnsureTopologyAsync(TopologyMode mode, CancellationToken ct)
    {
        if (mode == TopologyMode.None)
        {
            return new TopologyReport([]);
        }

        var open = await connection.GetAsync(ct).ConfigureAwait(false);
        return new TopologyReport(await RabbitMqTopology.EnsureExchangeAsync(open, Exchange, mode, ct).ConfigureAwait(false) ? [] : [Exchange]);
    }

    // Healthy while the connection is open and not blocked by the broker. The description names the exception's type, never its message,
    // which may hold the broker's host or user.
    public async ValueTask<HealthCheckResult> CheckHealthAsync(CancellationToken ct)
    {
        try
        {
            await connection.GetAsync(ct).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return HealthCheckResult.Unhealthy($"The RabbitMQ broker is unreachable ({exception.GetType().Name}).");
        }

        return connection.IsOpen ? HealthCheckResult.Healthy() : HealthCheckResult.Unhealthy("The connection to the RabbitMQ broker is closed or blocked.");
    }
}
