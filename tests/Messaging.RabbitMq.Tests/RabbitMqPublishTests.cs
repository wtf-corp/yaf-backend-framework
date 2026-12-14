using System.Text;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;
using YAF.Infrastructure.Messaging;
using YAF.Infrastructure.Messaging.Transports;
using YAF.Messaging.RabbitMq;
using YAF.Testing.Integration;

namespace Messaging.RabbitMq.Tests;

// 06 §3.1 step 2 (publish awaits the confirmation), §5 (structured mode, size), §6.1 (publisher confirms, max size); 18 §2 item (iii);
// plan 0028, T14. Each test names its own service, so its exchange and its queue are its own.
[Trait("Category", "Docker")]
[Trait("Category", "Broker:RabbitMq")]
public sealed class RabbitMqPublishTests(YafRabbitMqFixture broker) : IClassFixture<YafRabbitMqFixture>, IAsyncDisposable
{
    private const string Type = "tests.publish.session-published.v1";

    private readonly Stack<IAsyncDisposable> _owned = new();

    [Fact]
    public async Task Publish_ReturnsAfterTheConfirm_AndTheMessageArrivesAsSent()
    {
        var ct = TestContext.Current.CancellationToken;
        var transport = await ProvisionedAsync("sent", ct);
        var (channel, queue) = await BoundQueueAsync("tests.sent.events", ct);
        var message = new OutgoingMessage("0193b2c4-0000-7000-8000-000000000001", Type, "{\"specversion\":\"1.0\"}"u8.ToArray())
        {
            PartitionKey = "0193b2c4-0000-7000-8000-00000000000a:session-1",
        };

        await transport.PublishAsync(message, ct);

        var received = await channel.BasicGetAsync(queue, autoAck: true, ct);
        received.Should().NotBeNull();
        received!.Body.ToArray().Should().Equal(message.Body.ToArray());
        received.RoutingKey.Should().Be(Type);
        received.BasicProperties.MessageId.Should().Be(message.Id);
        received.BasicProperties.Type.Should().Be(Type);
        received.BasicProperties.ContentType.Should().Be("application/cloudevents+json");
        received.BasicProperties.Persistent.Should().BeTrue();
        Header(received, "yaf-partition").Should().Be("0193b2c4-0000-7000-8000-00000000000a:session-1");
    }

    [Fact]
    public async Task Publish_AboveMaxMessageBytes_ThrowsAndSendsNothing()
    {
        var ct = TestContext.Current.CancellationToken;
        var transport = await ProvisionedAsync("oversized", ct, maxMessageBytes: 16);
        var (channel, queue) = await BoundQueueAsync("tests.oversized.events", ct);

        var publish = async () => await transport.PublishAsync(new OutgoingMessage("id-1", Type, new byte[17]), ct).ConfigureAwait(false);

        await publish.Should().ThrowAsync<InvalidOperationException>().WithMessage("*Messaging:RabbitMq:MaxMessageBytes*");
        (await channel.MessageCountAsync(queue, ct)).Should().Be(0);
    }

    [Fact]
    public async Task PublishBatch_SendsAllAndAwaitsEachConfirm()
    {
        var ct = TestContext.Current.CancellationToken;
        var transport = await ProvisionedAsync("batch", ct);
        var (channel, queue) = await BoundQueueAsync("tests.batch.events", ct);
        OutgoingMessage[] messages = [new("id-1", Type, "1"u8.ToArray()), new("id-2", Type, "2"u8.ToArray()), new("id-3", Type, "3"u8.ToArray())];

        await transport.PublishBatchAsync(messages, ct);

        (await channel.MessageCountAsync(queue, ct)).Should().Be(3);
    }

    [Fact]
    public async Task Publish_ToAnExchangeWithoutQueue_Completes()
    {
        var ct = TestContext.Current.CancellationToken;
        var transport = await ProvisionedAsync("unbound", ct);

        var publish = async () => await transport.PublishAsync(new OutgoingMessage("id-1", Type, "{}"u8.ToArray()), ct).ConfigureAwait(false);

        await publish.Should().NotThrowAsync();
    }

    // 18 §2 item (iii): <tenant id>:<key> with up to 237 characters, a 36-character tenant id, the colon and a key of 200.
    [Fact]
    public async Task PartitionKeyOf237Characters_ArrivesUnchanged()
    {
        var ct = TestContext.Current.CancellationToken;
        var transport = await ProvisionedAsync("long-key", ct);
        var (channel, queue) = await BoundQueueAsync("tests.long-key.events", ct);
        var key = "0193b2c4-0000-7000-8000-00000000000a:" + new string('k', 200);

        await transport.PublishAsync(new OutgoingMessage("id-1", Type, "{}"u8.ToArray()) { PartitionKey = key }, ct);

        key.Should().HaveLength(237);
        Header((await channel.BasicGetAsync(queue, autoAck: true, ct))!, "yaf-partition").Should().Be(key);
    }

    // The exchange was never declared: the broker closes the channel with NOT_FOUND, and the publish must fail rather than return.
    [Fact]
    public async Task Publish_OnABrokenChannel_Throws()
    {
        var ct = TestContext.Current.CancellationToken;
        var transport = Transport(Connect(), "broken", new RabbitMqTransportOptions());

        var publish = async () => await transport.PublishAsync(new OutgoingMessage("id-1", Type, "{}"u8.ToArray()), ct).ConfigureAwait(false);

        await publish.Should().ThrowAsync<OperationInterruptedException>();
    }

    // Research §2: a full classic queue with x-overflow reject-publish makes the broker nack the publish, and PublishAsync must throw.
    [Fact]
    public async Task NackFromAFullQueue_FailsThePublish()
    {
        var ct = TestContext.Current.CancellationToken;
        var transport = await ProvisionedAsync("full", ct);
        var channel = await TestChannelAsync(ct);
        var queue = (await channel.QueueDeclareAsync(string.Empty, durable: false, exclusive: true, autoDelete: true, new Dictionary<string, object?>
        {
            ["x-queue-type"] = "classic",
            ["x-max-length"] = 1,
            ["x-overflow"] = "reject-publish",
        }, cancellationToken: ct)).QueueName;
        await channel.QueueBindAsync(queue, "tests.full.events", Type, cancellationToken: ct);
        await transport.PublishAsync(new OutgoingMessage("id-1", Type, "{}"u8.ToArray()), ct);

        var publish = async () => await transport.PublishAsync(new OutgoingMessage("id-2", Type, "{}"u8.ToArray()), ct).ConfigureAwait(false);

        await publish.Should().ThrowAsync<PublishException>();
        (await channel.MessageCountAsync(queue, ct)).Should().Be(1);
    }

    // Disposes what the test opened, the last first.
    public async ValueTask DisposeAsync()
    {
        while (_owned.TryPop(out var owned))
        {
            await owned.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static string? Header(BasicGetResult received, string name) =>
        received.BasicProperties.Headers?.TryGetValue(name, out var value) == true && value is byte[] bytes ? Encoding.UTF8.GetString(bytes) : null;

    private static RabbitMqTransport Transport(RabbitMqConnection connection, string service, RabbitMqTransportOptions rabbit) =>
        new(connection, Options.Create(new MessagingOptions { App = "tests", Service = service, Transport = "RabbitMq" }), Options.Create(rabbit),
            TimeProvider.System);

    private async Task<RabbitMqTransport> ProvisionedAsync(string service, CancellationToken ct, int maxMessageBytes = 16_777_216)
    {
        var transport = Transport(Connect(), service, new RabbitMqTransportOptions { MaxMessageBytes = maxMessageBytes });
        (await transport.EnsureTopologyAsync(TopologyMode.Provision, ct).ConfigureAwait(false)).IsComplete.Should().BeTrue();
        return transport;
    }

    private RabbitMqConnection Connect()
    {
        var connection = new RabbitMqConnection(broker.ConnectionString, new FakeLogger<RabbitMqConnection>());
        _owned.Push(connection);
        return connection;
    }

    // A queue of the test's own connection, bound to the exchange for the type, as a consuming service's queue is.
    private async Task<(IChannel Channel, string Queue)> BoundQueueAsync(string exchange, CancellationToken ct)
    {
        var channel = await TestChannelAsync(ct).ConfigureAwait(false);
        var queue = (await channel.QueueDeclareAsync(cancellationToken: ct).ConfigureAwait(false)).QueueName;
        await channel.QueueBindAsync(queue, exchange, Type, cancellationToken: ct).ConfigureAwait(false);
        return (channel, queue);
    }

    private async Task<IChannel> TestChannelAsync(CancellationToken ct)
    {
        var connection = await new ConnectionFactory { Uri = new Uri(broker.ConnectionString) }.CreateConnectionAsync(ct).ConfigureAwait(false);
        _owned.Push(connection);
        var channel = await connection.CreateChannelAsync(cancellationToken: ct).ConfigureAwait(false);
        _owned.Push(channel);
        return channel;
    }
}
