using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;
using YAF.Infrastructure.Messaging.Transports;

namespace YAF.Messaging.RabbitMq;

// The publishing side of the topology on RabbitMQ (06 §6, §6.1; ADR-0046 decision 1; plan 0028, T13): the host's durable topic exchange,
// <Messaging:App>.<Messaging:Service>.events. Provision declares it, which is idempotent; Validate declares it passively, and NOT_FOUND means
// missing. The caller asks nothing in None. Each call has a channel of its own: the broker closes one whose passive declaration fails.
internal static class RabbitMqTopology
{
    private const ushort NotFound = 404;

    // Whether the exchange exists after the call.
    public static async ValueTask<bool> EnsureExchangeAsync(IConnection connection, string exchange, TopologyMode mode, CancellationToken ct)
    {
        var channel = await connection.CreateChannelAsync(cancellationToken: ct).ConfigureAwait(false);
        await using (channel.ConfigureAwait(false))
        {
            try
            {
                await channel.ExchangeDeclareAsync(exchange, ExchangeType.Topic, durable: true, autoDelete: false, passive: mode != TopologyMode.Provision,
                    cancellationToken: ct).ConfigureAwait(false);
                return true;
            }
            catch (OperationInterruptedException exception) when (mode == TopologyMode.Validate && exception.ShutdownReason?.ReplyCode == NotFound)
            {
                return false;
            }
        }
    }
}
