using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using YAF.Infrastructure.Messaging;
using YAF.Infrastructure.Messaging.Transports;

namespace YAF.Messaging.RabbitMq;

// The RabbitMQ transport (06 §6, §6.1; ADR-0044; plan 0028). T13: the connection, the host's exchange and health. The capabilities are those
// 06 §6.1 gives the column RabbitMQ: order per key by single active consumer, dead letters to <queue>.dead. T14: publishing, with publisher
// confirms. Subscribing (T25) comes with its ticket; Subscribe creates or checks the consuming side, then opens the subscription, which takes
// a delivery's time and a retry's delay from the host's clock (plan 0030, T9). Nothing public registers the transport before T18.
internal sealed class RabbitMqTransport(
    RabbitMqConnection connection, IOptions<MessagingOptions> options, IOptions<RabbitMqTransportOptions> rabbitOptions, TimeProvider time)
    : IMessageTransport
{
    private readonly RabbitMqPublisher _publisher = new(connection, rabbitOptions.Value.MaxMessageBytes);

    // The key of Messaging:Transport the transport is registered under.
    internal const string Key = "RabbitMq";

    public string Name => "rabbitmq";

    public TransportCapabilities Capabilities => TransportCapabilities.Ordering | TransportCapabilities.DeadLetter;

    private string Exchange => $"{options.Value.App}.{options.Value.Service}.events";

    public ValueTask PublishAsync(OutgoingMessage message, CancellationToken ct) => _publisher.PublishAsync(Exchange, message, ct);

    public ValueTask PublishBatchAsync(IReadOnlyList<OutgoingMessage> messages, CancellationToken ct) =>
        _publisher.PublishBatchAsync(Exchange, messages, ct);

    // IMessageTransport.Subscribe is synchronous and the client asynchronous only: the one blocking wait, a start-time call that
    // MessageConsumer.StartAsync makes; it runs on the thread pool, so no synchronisation context can deadlock it. A failure that names no
    // step, such as an unreachable broker, still names the queue and the mode.
    public IAsyncDisposable Subscribe(SubscriptionSpec spec, MessageHandler onMessage)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(onMessage);
        try
        {
            return Task.Run(async () =>
            {
                var open = await connection.GetAsync(CancellationToken.None).ConfigureAwait(false);
                await RabbitMqTopology.EnsureSubscriptionAsync(open, spec, rabbitOptions.Value.MaxDeliveries, CancellationToken.None).ConfigureAwait(false);
                return await RabbitMqSubscription.OpenAsync(
                    open, spec, rabbitOptions.Value, time, connection.Logger, onMessage, CancellationToken.None).ConfigureAwait(false);
            }).GetAwaiter().GetResult();
        }
        catch (Exception exception) when (exception is not InvalidOperationException)
        {
            throw new InvalidOperationException(
                $"The RabbitMQ transport could not subscribe on queue {spec.Queue} (Messaging:Topology {spec.Topology}, {exception.GetType().Name}).",
                exception);
        }
    }

    // Registers the transport under its key over the host's RabbitMqConnection, which the caller registers; AddRabbitMq (T18) makes it public.
    internal static void Register(IServiceCollection services) =>
        services.TryAddKeyedSingleton<IMessageTransport>(Key, (provider, _) => new RabbitMqTransport(provider.GetRequiredService<RabbitMqConnection>(),
            provider.GetRequiredService<IOptions<MessagingOptions>>(), provider.GetRequiredService<IOptions<RabbitMqTransportOptions>>(),
            provider.GetRequiredService<TimeProvider>()));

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
