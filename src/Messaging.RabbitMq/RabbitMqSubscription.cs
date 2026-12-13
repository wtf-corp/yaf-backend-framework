using System.Globalization;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using YAF.Infrastructure.Messaging.Transports;

namespace YAF.Messaging.RabbitMq;

// One subscription on its queue (06 §6; plan 0028, T25): a channel of its own with prefetch MaxConcurrency and an AsyncEventingBasicConsumer,
// registered before OpenAsync returns, since BasicConsumeAsync awaits basic.consume-ok. Each delivery goes to the handler, MessageDispatcher,
// which catches what a handler throws. The settlements (06 §4 step 5, §6.1 as amended; plan 0028, T15, Q5, deviation 2): Ack acknowledges;
// Retry holds the delivery, waits RetryDelay and hands the message to the handler again, up to MaxDeliveries; DeadLetter, and Retry at
// MaxDeliveries, publish a copy to <queue>.dead through the default exchange with the reason, await its confirmation and then acknowledge.
// The delivery count is the broker's x-delivery-count + 1, raised by each retry in this process. Order comes with T16, the graceful stop
// with T17. Checked against RabbitMQ.Client 7.3.0 (XML docs, research §2).
internal sealed class RabbitMqSubscription(IChannel channel, string queue, RabbitMqTransportOptions options, MessageHandler onMessage)
    : IAsyncDisposable
{
    private const string DeliveryCountHeader = "x-delivery-count";

    private const string ReasonHeader = "yaf-dead-letter-reason";

    private const string MaxDeliveriesReason = "Messaging:RabbitMq:MaxDeliveries";

    // Publisher confirmations with tracking: a dead letter's copy is confirmed, or returned when <queue>.dead does not exist, before the
    // original is acknowledged.
    private static readonly CreateChannelOptions s_confirmed = new(publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true);

    private readonly CancellationTokenSource _stopping = new();

    public static async ValueTask<RabbitMqSubscription> OpenAsync(
        IConnection connection, SubscriptionSpec spec, RabbitMqTransportOptions options, MessageHandler onMessage, CancellationToken ct)
    {
        var channel = await connection.CreateChannelAsync(s_confirmed, ct).ConfigureAwait(false);
        var subscription = new RabbitMqSubscription(channel, spec.Queue, options, onMessage);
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

    // Cancels a retry's wait and the handlers' token; closing the channel returns every unsettled delivery to the queue (research §4).
    public async ValueTask DisposeAsync()
    {
        await _stopping.CancelAsync().ConfigureAwait(false);
        await channel.DisposeAsync().ConfigureAwait(false);
        _stopping.Dispose();
    }

    private async Task OnReceivedAsync(object sender, BasicDeliverEventArgs args)
    {
        var properties = args.BasicProperties;
        var body = args.Body.ToArray();
        var count = DeliveryCount(properties);
        var receivedAt = TimeProvider.System.GetUtcNow();
        try
        {
            var settlement = await HandleAsync(properties, args.RoutingKey, body, count, receivedAt).ConfigureAwait(false);
            while (settlement.Kind == SettlementKind.Retry && count < options.MaxDeliveries)
            {
                await Task.Delay(options.RetryDelay, TimeProvider.System, _stopping.Token).ConfigureAwait(false);
                settlement = await HandleAsync(properties, args.RoutingKey, body, ++count, receivedAt).ConfigureAwait(false);
            }

            await SettleAsync(args.DeliveryTag, properties, body, settlement).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_stopping.IsCancellationRequested)
        {
            // Stopped while handling or waiting: the delivery stays unsettled, and closing the channel returns it to the queue.
        }
    }

    private ValueTask<Settlement> HandleAsync(IReadOnlyBasicProperties properties, string routingKey, byte[] body, int count, DateTimeOffset receivedAt) =>
        onMessage(new IncomingMessage(properties.MessageId ?? string.Empty, properties.Type ?? routingKey, body, count, receivedAt), _stopping.Token);

    // Settles without the stopping token, so that a dead letter whose copy was published is also acknowledged.
    private async ValueTask SettleAsync(ulong deliveryTag, IReadOnlyBasicProperties properties, byte[] body, Settlement settlement)
    {
        if (settlement.Kind != SettlementKind.Ack)
        {
            var headers = properties.Headers is { } carried
                ? new Dictionary<string, object?>(carried, StringComparer.Ordinal) : new Dictionary<string, object?>(StringComparer.Ordinal);
            headers[ReasonHeader] = settlement.Kind == SettlementKind.DeadLetter ? settlement.Reason : MaxDeliveriesReason;
            var copy = new BasicProperties
            {
                MessageId = properties.MessageId,
                Type = properties.Type,
                ContentType = properties.ContentType,
                Persistent = true,
                Headers = headers,
            };
            try
            {
                await channel.BasicPublishAsync(string.Empty, $"{queue}.dead", mandatory: true, copy, body).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException && channel.IsOpen)
            {
                // Not confirmed: the message goes back to the queue, and the broker's x-delivery-limit is the backstop.
                await channel.BasicNackAsync(deliveryTag, multiple: false, requeue: true).ConfigureAwait(false);
                return;
            }
        }

        await channel.BasicAckAsync(deliveryTag, multiple: false).ConfigureAwait(false);
    }

    // The broker's count of earlier deliveries (a quorum queue's x-delivery-count, absent on the first) plus this one.
    private static int DeliveryCount(IReadOnlyBasicProperties properties) =>
        properties.Headers?.TryGetValue(DeliveryCountHeader, out var earlier) == true && earlier is long or int
            ? (int)Math.Clamp(Convert.ToInt64(earlier, CultureInfo.InvariantCulture), 0, int.MaxValue - 1) + 1
            : 1;
}
