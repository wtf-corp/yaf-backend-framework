using System.Globalization;
using System.Text;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using RabbitMQ.Client.Exceptions;
using YAF.Application.Telemetry;
using YAF.Infrastructure.Messaging.Transports;

namespace YAF.Messaging.RabbitMq;

// One subscription on its queue (06 §6; plan 0028, T25): a channel of its own with prefetch MaxConcurrency and an AsyncEventingBasicConsumer,
// registered before OpenAsync returns, since BasicConsumeAsync awaits basic.consume-ok. Each delivery goes to the handler, MessageDispatcher,
// which catches what a handler throws. The settlements (06 §4 step 5, §6.1 as amended; plan 0028, T15, Q5, deviation 2): Ack acknowledges;
// Retry holds the delivery, waits RetryDelay and hands the message to the handler again, up to MaxDeliveries; DeadLetter, and Retry at
// MaxDeliveries, publish a copy to <queue>.dead through the default exchange with the reason, await its confirmation and then acknowledge.
// The delivery count is the broker's x-delivery-count + 1, raised by each retry in this process. Order (06 §4, §6.1; plan 0029 Q1; plan 0028,
// T16): the client hands deliveries over one at a time in the channel's order (dispatch concurrency 1), and the callback only queues them; up
// to MaxConcurrency run at once, and in an ordered subscription one of a partition key (the header yaf-partition, <tenant id>:<key>) at a time,
// in the order they came, a retry included. Its prefetch is MaxConcurrency x 4, so a held key blocks the other keys only once its messages fill
// the window. Stop (06 §7 as amended, 18 §2 item (ii); plan 0028, T17): disposal cancels the consumer and the handlers' token, so that no new
// delivery starts and a retry's wait ends, waits until each handler in flight has returned and its settlement is recorded, and only then
// closes the channel, which returns every unsettled delivery to the queue. A handler that ignores the token holds the disposal. Checked
// against RabbitMQ.Client 7.3.0 (XML docs and source, research §2): BasicCancelAsync with noWait false awaits basic.cancel-ok; it does not
// wait for handlers, which run outside the client's callback. A delivery's time and a retry's delay come from the host's clock (plan 0030, T9).
// The cancel is best effort: one that fails still lets the disposal drain and close. A settlement that fails, such as an acknowledgement on a
// channel the broker closed, logs 6003 with the exception's type and the queue; the delivery is returned when the channel closes (plan 0030, T10).
internal sealed partial class RabbitMqSubscription(
    IChannel channel, SubscriptionSpec spec, RabbitMqTransportOptions options, TimeProvider time, ILogger logger, MessageHandler onMessage)
    : IAsyncDisposable
{
    private const string PartitionHeader = "yaf-partition";

    private const int OrderedPrefetchFactor = 4;

    private const string DeliveryCountHeader = "x-delivery-count";

    private const string ReasonHeader = "yaf-dead-letter-reason";

    private const string MaxDeliveriesReason = "Messaging:RabbitMq:MaxDeliveries";

    // Publisher confirmations with tracking: a dead letter's copy is confirmed, or returned when <queue>.dead does not exist, before the
    // original is acknowledged.
    private static readonly CreateChannelOptions s_confirmed = new(publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true);

    private readonly CancellationTokenSource _stopping = new();
    private readonly TaskCompletionSource _drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Lock _gate = new();
    private readonly List<Delivery> _waiting = [];
    private readonly HashSet<string> _busyKeys = new(StringComparer.Ordinal);
    private int _handling;
    private string? _consumerTag;
    private bool _stopped;

    // Test hooks (plan 0030, T10): the subscription's channel, which a test closes under a handler, and a step run just before basic.cancel,
    // which a test makes throw; null outside tests.
    internal IChannel Channel => channel;

    internal Action? BeforeCancel { get; set; }

    public static async ValueTask<RabbitMqSubscription> OpenAsync(
        IConnection connection, SubscriptionSpec spec, RabbitMqTransportOptions options, TimeProvider time, ILogger logger, MessageHandler onMessage,
        CancellationToken ct)
    {
        var channel = await connection.CreateChannelAsync(s_confirmed, ct).ConfigureAwait(false);
        var subscription = new RabbitMqSubscription(channel, spec, options, time, logger, onMessage);
        try
        {
            var prefetch = (long)spec.MaxConcurrency * (spec.Ordered ? OrderedPrefetchFactor : 1);
            await channel.BasicQosAsync(0, (ushort)Math.Min(prefetch, ushort.MaxValue), global: false, ct).ConfigureAwait(false);
            var consumer = new AsyncEventingBasicConsumer(channel);
            consumer.ReceivedAsync += subscription.OnReceivedAsync;
            subscription._consumerTag = await channel.BasicConsumeAsync(spec.Queue, autoAck: false, consumer, ct).ConfigureAwait(false);
            return subscription;
        }
        catch
        {
            await subscription.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    // Idempotent: a second call awaits the first. The token source is disposed last, once no handler, retry wait or callback can read it.
    public async ValueTask DisposeAsync()
    {
        bool first;
        lock (_gate)
        {
            first = !_stopped;
            _stopped = true;
            if (first && _handling == 0)
            {
                _drained.TrySetResult();
            }
        }

        if (!first)
        {
            await _closed.Task.ConfigureAwait(false);
            return;
        }

        try
        {
            await CancelConsumerAsync().ConfigureAwait(false);
            await _stopping.CancelAsync().ConfigureAwait(false);
            await _drained.Task.ConfigureAwait(false);
            await channel.DisposeAsync().ConfigureAwait(false);
            _stopping.Dispose();
        }
        finally
        {
            _closed.TrySetResult();
        }
    }

    private async Task CancelConsumerAsync()
    {
        // On a closed channel there is nothing to cancel, and RabbitMQ.Client 7.3.0's basic.cancel there leaves a faulted task of its own
        // unobserved besides the AlreadyClosedException it throws.
        if (_consumerTag is not { } tag || !channel.IsOpen)
        {
            return;
        }

        try
        {
            BeforeCancel?.Invoke();
            await channel.BasicCancelAsync(tag, noWait: false, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // The channel is closed already (AlreadyClosedException included), or the cancel failed otherwise, a timeout for one: closing the
            // channel after the drain stops the deliveries in any case.
        }
    }

    // The body is copied, since its memory is the client's once the callback returns; the properties are a copy already.
    private Task OnReceivedAsync(object sender, BasicDeliverEventArgs args)
    {
        var key = spec.Ordered ? PartitionKey(args.BasicProperties) : null;
        lock (_gate)
        {
            _waiting.Add(new Delivery(args.DeliveryTag, args.BasicProperties, args.RoutingKey, args.Body.ToArray(), key, time.GetUtcNow()));
        }

        Schedule();
        return Task.CompletedTask;
    }

    // Starts every waiting delivery whose key is free, in the order they came, while fewer than MaxConcurrency run. A key skipped once stays
    // blocked for the rest of the pass, so no later message of it passes an earlier one.
    private void Schedule()
    {
        lock (_gate)
        {
            var blocked = new HashSet<string>(_busyKeys, StringComparer.Ordinal);
            for (var index = 0; index < _waiting.Count && _handling < spec.MaxConcurrency && !_stopped; index++)
            {
                var delivery = _waiting[index];
                if (delivery.Key is { } key && !blocked.Add(key))
                {
                    continue;
                }

                _waiting.RemoveAt(index--);
                if (delivery.Key is not null)
                {
                    _busyKeys.Add(delivery.Key);
                }

                _handling++;
                _ = Task.Run(() => RunAsync(delivery));
            }
        }
    }

    // Handles a delivery, retries it in place up to MaxDeliveries, settles it, then frees its key and its place.
    private async Task RunAsync(Delivery delivery)
    {
        var (properties, body) = (delivery.Properties, delivery.Body);
        var count = DeliveryCount(properties);
        try
        {
            var settlement = await HandleAsync(properties, delivery.RoutingKey, body, count, delivery.ReceivedAt).ConfigureAwait(false);
            while (settlement.Kind == SettlementKind.Retry && count < options.MaxDeliveries)
            {
                await Task.Delay(options.RetryDelay, time, _stopping.Token).ConfigureAwait(false);
                settlement = await HandleAsync(properties, delivery.RoutingKey, body, ++count, delivery.ReceivedAt).ConfigureAwait(false);
            }

            await SettleAsync(delivery.Tag, properties, body, settlement).ConfigureAwait(false);
        }
        catch (Exception exception) when (_stopping.IsCancellationRequested
            && exception is OperationCanceledException or ObjectDisposedException or AlreadyClosedException)
        {
            // Stopped while handling, waiting, or settling on the closed channel (a token or channel already disposed): the delivery stays
            // unsettled, and closing the channel returns it to the queue.
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // Outside a stop, what escapes is a failed settlement, such as an acknowledgement on a channel the broker closed: the delivery
            // stays unsettled, and the broker returns it to the queue once the channel is gone.
            Log.SettlementFailed(logger, exception.GetType().FullName ?? exception.GetType().Name, spec.Queue);
        }
        finally
        {
            lock (_gate)
            {
                if (delivery.Key is not null)
                {
                    _busyKeys.Remove(delivery.Key);
                }

                // Only now, with the settlement recorded, may a disposal waiting for this handler return.
                if (--_handling == 0 && _stopped)
                {
                    _drained.TrySetResult();
                }
            }

            Schedule();
        }
    }

    // The message as published: its content type and its own headers, without the transport's and the broker's (06 §6.2). A handler that
    // throws has not handled the message, which is retried, as InMemorySubscription does; one cancelled while stopping stays unsettled.
    private async ValueTask<Settlement> HandleAsync(
        IReadOnlyBasicProperties properties, string routingKey, byte[] body, int count, DateTimeOffset receivedAt)
    {
        var (id, type, headers) = (properties.MessageId ?? string.Empty, properties.Type ?? routingKey, OwnHeaders(properties));
        var message = properties.ContentType is { } contentType
            ? new IncomingMessage(id, type, body, count, receivedAt) { ContentType = contentType, Headers = headers }
            : new IncomingMessage(id, type, body, count, receivedAt) { Headers = headers };

        try
        {
            return await onMessage(message, _stopping.Token).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException
            && !(_stopping.IsCancellationRequested && exception is OperationCanceledException))
        {
            return Settlement.Retry;
        }
    }

    // The publisher writes each header of the message as a string, which arrives as an AMQP long string, a byte array.
    private static Dictionary<string, string> OwnHeaders(IReadOnlyBasicProperties properties)
    {
        var headers = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, value) in properties.Headers ?? new Dictionary<string, object?>())
        {
            if (value is byte[] bytes && name is not (PartitionHeader or ReasonHeader or DeliveryCountHeader))
            {
                headers[name] = Encoding.UTF8.GetString(bytes);
            }
        }

        return headers;
    }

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
                await channel.BasicPublishAsync(string.Empty, $"{spec.Queue}.dead", mandatory: true, copy, body).ConfigureAwait(false);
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

    // The key the publisher gave (<tenant id>:<key>), which arrives as an AMQP long string, a byte array; null for none.
    private static string? PartitionKey(IReadOnlyBasicProperties properties) =>
        properties.Headers?.TryGetValue(PartitionHeader, out var key) == true && key is byte[] bytes ? Encoding.UTF8.GetString(bytes) : null;

    private static partial class Log
    {
        [LoggerMessage(EventId = TelemetryCatalog.BrokerSettlementFailed, EventName = nameof(TelemetryCatalog.BrokerSettlementFailed),
            Level = LogLevel.Warning, Message = "Settling a delivery on queue {Queue} failed with {ExceptionType}; the broker returns the message to the queue")]
        public static partial void SettlementFailed(ILogger logger, string exceptionType, string queue);
    }

    private sealed record Delivery(ulong Tag, IReadOnlyBasicProperties Properties, string RoutingKey, byte[] Body, string? Key, DateTimeOffset ReceivedAt);
}
