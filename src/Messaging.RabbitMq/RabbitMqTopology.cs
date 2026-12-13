using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;
using YAF.Infrastructure.Messaging.Transports;

namespace YAF.Messaging.RabbitMq;

// The publishing side of the topology on RabbitMQ (06 §6, §6.1; ADR-0046 decision 1; plan 0028, T13): the host's durable topic exchange,
// <Messaging:App>.<Messaging:Service>.events. Provision declares it, which is idempotent; Validate declares it passively, and NOT_FOUND means
// missing. The caller asks nothing in None. Each call has a channel of its own: the broker closes one whose passive declaration fails.
// T25: the consuming side as SubscriptionSpec.Topology says, the source exchanges, the quorum queue, <queue>.dead and one binding per type
// from each source exchange. Validate checks only that exchanges and queues exist (owner's decision on #1592): AMQP 0-9-1 cannot check a
// binding or a queue's arguments.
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

    // Throws, naming what failed and the mode, when something is missing or a queue exists with other arguments.
    public static async ValueTask EnsureSubscriptionAsync(IConnection connection, SubscriptionSpec spec, int maxDeliveries, CancellationToken ct)
    {
        if (spec.Topology == TopologyMode.None)
        {
            return;
        }

        var provision = spec.Topology == TopologyMode.Provision;
        var dead = spec.Queue + ".dead";
        var channel = await connection.CreateChannelAsync(cancellationToken: ct).ConfigureAwait(false);
        await using (channel.ConfigureAwait(false))
        {
            foreach (var topic in spec.Topics)
            {
                await StepAsync($"exchange {topic}", spec, () => channel.ExchangeDeclareAsync(topic, ExchangeType.Topic, durable: true, autoDelete: false,
                    passive: !provision, cancellationToken: ct)).ConfigureAwait(false);
            }

            await StepAsync($"queue {spec.Queue}", spec, () => channel.QueueDeclareAsync(spec.Queue, durable: true, exclusive: false, autoDelete: false,
                provision ? QueueArguments(spec, dead, maxDeliveries) : null, passive: !provision, cancellationToken: ct)).ConfigureAwait(false);
            await StepAsync($"queue {dead}", spec, () => channel.QueueDeclareAsync(dead, durable: true, exclusive: false, autoDelete: false,
                provision ? new Dictionary<string, object?> { ["x-queue-type"] = "quorum" } : null, passive: !provision, cancellationToken: ct))
                .ConfigureAwait(false);
            // Provision only: Validate checks no binding, by the owner's decision on #1592.
            foreach (var (topic, type) in provision ? spec.Topics.SelectMany(topic => spec.Types.Select(type => (topic, type))) : [])
            {
                await StepAsync($"binding {type} from exchange {topic}", spec, () => channel.QueueBindAsync(spec.Queue, topic, type, cancellationToken: ct))
                    .ConfigureAwait(false);
            }
        }
    }

    // Quorum (06 §6.1): single active consumer keeps the order per key (Q5); the delivery limit is the broker's backstop to MaxDeliveries; a
    // dead letter goes through the default exchange to <queue>.dead, at least once (research §4).
    private static Dictionary<string, object?> QueueArguments(SubscriptionSpec spec, string dead, int maxDeliveries) => new(StringComparer.Ordinal)
    {
        ["x-queue-type"] = "quorum",
        ["x-single-active-consumer"] = spec.Ordered,
        ["x-delivery-limit"] = maxDeliveries,
        ["x-dead-letter-exchange"] = "",
        ["x-dead-letter-routing-key"] = dead,
        ["x-dead-letter-strategy"] = "at-least-once",
        ["x-overflow"] = "reject-publish",
    };

    // The broker's reply code only: its reply text may hold the virtual host.
    private static async Task StepAsync(string what, SubscriptionSpec spec, Func<Task> step)
    {
        try
        {
            await step().ConfigureAwait(false);
        }
        catch (OperationInterruptedException exception)
        {
            throw new InvalidOperationException(
                $"The RabbitMQ transport could not {(spec.Topology == TopologyMode.Provision ? "declare" : "find")} {what} for the subscription of "
                + $"queue {spec.Queue} (Messaging:Topology {spec.Topology}, reply code {exception.ShutdownReason?.ReplyCode}).", exception);
        }
    }
}
