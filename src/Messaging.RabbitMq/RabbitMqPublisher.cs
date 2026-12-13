using System.Collections.Concurrent;
using RabbitMQ.Client;
using YAF.Infrastructure.Messaging.Transports;

namespace YAF.Messaging.RabbitMq;

// Publishes to the host's topic exchange with publisher confirms (06 §3.1 step 2, §5, §6.1; plan 0028, T14). The envelope travels in
// structured mode as the body, routing key the wire name, mandatory false, persistent, with message_id, type, content_type and the header
// yaf-partition holding the key the relay gives (<tenant id>:<key>). The channels have confirmations and their tracking on, so
// BasicPublishAsync returns once the broker confirmed and throws on a nack or a broken channel. A channel that failed is disposed, never
// pooled again. Nothing is logged: the relay records the failure. Checked against RabbitMQ.Client 7.3.0 (its XML docs and research §2).
internal sealed class RabbitMqPublisher(RabbitMqConnection connection, int maxMessageBytes)
{
    private const int PooledChannels = 4;

    private const string PartitionHeader = "yaf-partition";

    // No rate limiter: the relay bounds how many messages are in flight.
    private readonly CreateChannelOptions _confirmed = new(publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true);
    private readonly ConcurrentQueue<IChannel> _idle = new();

    public async ValueTask PublishAsync(string exchange, OutgoingMessage message, CancellationToken ct)
    {
        CheckSize(message);
        var channel = await RentAsync(ct).ConfigureAwait(false);
        try
        {
            await SendAsync(channel, exchange, message, ct).ConfigureAwait(false);
        }
        catch
        {
            await channel.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        await ReturnAsync(channel).ConfigureAwait(false);
    }

    // Checks every size first, so an oversized message sends none; then sends every message and awaits every confirmation.
    public async ValueTask PublishBatchAsync(string exchange, IReadOnlyList<OutgoingMessage> messages, CancellationToken ct)
    {
        foreach (var message in messages)
        {
            CheckSize(message);
        }

        var channel = await RentAsync(ct).ConfigureAwait(false);
        try
        {
            var confirmations = new Task[messages.Count];
            for (var i = 0; i < messages.Count; i++)
            {
                confirmations[i] = SendAsync(channel, exchange, messages[i], ct).AsTask();
            }

            await Task.WhenAll(confirmations).ConfigureAwait(false);
        }
        catch
        {
            await channel.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        await ReturnAsync(channel).ConfigureAwait(false);
    }

    private static ValueTask SendAsync(IChannel channel, string exchange, OutgoingMessage message, CancellationToken ct)
    {
        // The client serializes the headers after BasicPublishAsync may return, so each message gets a dictionary of its own.
        var headers = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (name, value) in message.Headers)
        {
            headers[name] = value;
        }

        if (message.PartitionKey is { } key)
        {
            headers[PartitionHeader] = key;
        }

        var properties = new BasicProperties
        {
            MessageId = message.Id,
            Type = message.Type,
            ContentType = message.ContentType,
            Persistent = true,
            Headers = headers,
        };
        return channel.BasicPublishAsync(exchange, message.Type, mandatory: false, properties, message.Body, ct);
    }

    private void CheckSize(OutgoingMessage message)
    {
        if (message.Body.Length > maxMessageBytes)
        {
            throw new InvalidOperationException(
                "The message is larger than Messaging:RabbitMq:MaxMessageBytes allows; it was not published.");
        }
    }

    private async ValueTask<IChannel> RentAsync(CancellationToken ct)
    {
        while (_idle.TryDequeue(out var pooled))
        {
            if (pooled.IsOpen)
            {
                return pooled;
            }

            await pooled.DisposeAsync().ConfigureAwait(false);
        }

        var open = await connection.GetAsync(ct).ConfigureAwait(false);
        return await open.CreateChannelAsync(_confirmed, ct).ConfigureAwait(false);
    }

    private async ValueTask ReturnAsync(IChannel channel)
    {
        if (channel.IsOpen && _idle.Count < PooledChannels)
        {
            _idle.Enqueue(channel);
            return;
        }

        await channel.DisposeAsync().ConfigureAwait(false);
    }
}
