using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;
using YAF.Infrastructure.Messaging.Transports;

namespace YAF.Messaging.RabbitMq;

// The publishing side of the topology on RabbitMQ (06 §6, §6.1; ADR-0046 decision 1; plan 0028, T13): the host's durable topic exchange,
// <Messaging:App>.<Messaging:Service>.events. Provision declares it, which is idempotent; Validate declares it passively and reports it
// missing on NOT_FOUND; the caller asks nothing in None. Each check runs on a channel of its own, since the broker closes a channel whose passive declaration fails.
internal static class RabbitMqTopology
{
    private const ushort NotFound = 404;

    public static async ValueTask<IReadOnlyList<string>> EnsureExchangesAsync(
        IConnection connection, IReadOnlyList<string> exchanges, TopologyMode mode, CancellationToken ct)
    {
        var missing = new List<string>();
        foreach (var exchange in exchanges)
        {
            var channel = await connection.CreateChannelAsync(cancellationToken: ct).ConfigureAwait(false);
            await using (channel.ConfigureAwait(false))
            {
                if (mode == TopologyMode.Provision)
                {
                    await channel.ExchangeDeclareAsync(exchange, ExchangeType.Topic, durable: true, autoDelete: false, cancellationToken: ct)
                        .ConfigureAwait(false);
                }
                else if (!await ExistsAsync(channel, exchange, ct).ConfigureAwait(false))
                {
                    missing.Add(exchange);
                }
            }
        }

        return missing;
    }

    private static async ValueTask<bool> ExistsAsync(IChannel channel, string exchange, CancellationToken ct)
    {
        try
        {
            await channel.ExchangeDeclarePassiveAsync(exchange, ct).ConfigureAwait(false);
            return true;
        }
        catch (OperationInterruptedException exception) when (exception.ShutdownReason?.ReplyCode == NotFound)
        {
            return false;
        }
    }
}
