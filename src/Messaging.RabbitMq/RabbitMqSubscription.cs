using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using YAF.Infrastructure.Messaging.Transports;

namespace YAF.Messaging.RabbitMq;

// One subscription on its queue (06 §6; plan 0028, T25): a channel of its own with prefetch MaxConcurrency and an AsyncEventingBasicConsumer,
// registered before OpenAsync returns, since BasicConsumeAsync awaits basic.consume-ok. Each delivery goes to the handler, MessageDispatcher,
// which catches what a handler throws; an Ack is acknowledged, every other answer returns the message to the queue. Retry, dead letters and
// the delivery count come with T15, order with T16, the graceful stop with T17. Checked against RabbitMQ.Client 7.3.0 (XML docs, research §2).
internal sealed class RabbitMqSubscription(IChannel channel, MessageHandler onMessage) : IAsyncDisposable
{
    private readonly CancellationTokenSource _stopping = new();

    public static async ValueTask<RabbitMqSubscription> OpenAsync(IConnection connection, SubscriptionSpec spec, MessageHandler onMessage, CancellationToken ct)
    {
        var channel = await connection.CreateChannelAsync(cancellationToken: ct).ConfigureAwait(false);
        var subscription = new RabbitMqSubscription(channel, onMessage);
        try
        {
            await channel.BasicQosAsync(0, (ushort)Math.Min(spec.MaxConcurrency, ushort.MaxValue), global: false, ct).ConfigureAwait(false);
            var consumer = new AsyncEventingBasicConsumer(channel);
            consumer.ReceivedAsync += subscription.OnReceivedAsync;
            await channel.BasicConsumeAsync(spec.Queue, autoAck: false, consumer, ct).ConfigureAwait(false);
            return subscription;
        }
        catch
        {
            await subscription.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    // Closing the channel returns every unacknowledged delivery to the queue (research §4).
    public async ValueTask DisposeAsync()
    {
        await _stopping.CancelAsync().ConfigureAwait(false);
        await channel.DisposeAsync().ConfigureAwait(false);
        _stopping.Dispose();
    }

    private async Task OnReceivedAsync(object sender, BasicDeliverEventArgs args)
    {
        var properties = args.BasicProperties;
        var message = new IncomingMessage(properties.MessageId ?? string.Empty, properties.Type ?? args.RoutingKey, args.Body.ToArray(), 1,
            TimeProvider.System.GetUtcNow());
        await SettleAsync(args.DeliveryTag, await onMessage(message, _stopping.Token).ConfigureAwait(false)).ConfigureAwait(false);
    }

    private ValueTask SettleAsync(ulong deliveryTag, Settlement settlement) => settlement.Kind == SettlementKind.Ack
        ? channel.BasicAckAsync(deliveryTag, multiple: false) : channel.BasicNackAsync(deliveryTag, multiple: false, requeue: true);
}
