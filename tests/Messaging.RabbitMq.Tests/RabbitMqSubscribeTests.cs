using System.Text;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;
using YAF.Application;
using YAF.Application.Messaging;
using YAF.Application.UnitOfWork;
using YAF.Core.Ids;
using YAF.Core.Messaging;
using YAF.Core.Results;
using YAF.Infrastructure.Messaging;
using YAF.Infrastructure.Messaging.Consuming;
using YAF.Infrastructure.Messaging.Transports;
using YAF.Messaging.RabbitMq;
using YAF.Testing;
using YAF.Testing.Integration;

namespace Messaging.RabbitMq.Tests;

// 06 §6 (Subscribe creates or checks the consuming side as SubscriptionSpec.Topology says; Validate fails the start), §6.1 (quorum queue,
// bindings, dead letter); plan 0028, T25, deviation 10. Each test names its own service and, where it matters, its own source exchange.
[Trait("Category", "Docker")]
[Trait("Category", "Broker:RabbitMq")]
public sealed class RabbitMqSubscribeTests(YafRabbitMqFixture broker) : IClassFixture<YafRabbitMqFixture>, IAsyncDisposable
{
    private readonly Stack<IAsyncDisposable> _owned = new();
    private readonly List<IHost> _hosts = [];

    [Fact]
    public async Task ValidateOnABrokerWithoutTheQueue_FailsTheStartNamingIt()
    {
        var ct = TestContext.Current.CancellationToken;
        var channel = await ChannelAsync(ct);
        await channel.ExchangeDeclareAsync("tests.catalog.events", ExchangeType.Topic, durable: true, cancellationToken: ct);
        await channel.ExchangeDeclareAsync("conference.validated.events", ExchangeType.Topic, durable: true, cancellationToken: ct);

        var start = () => StartHostAsync("validated", ct, TopologyMode.Validate);

        await start.Should().ThrowAsync<InvalidOperationException>().WithMessage("*could not find queue conference.validated for*Validate*");
    }

    [Fact]
    public async Task MessagePublishedRightAfterStart_IsDelivered()
    {
        var ct = TestContext.Current.CancellationToken;
        var received = await StartHostAsync("late", ct);
        var producer = Transport(Connect(), "catalog", "tests");
        var body = $$"""
            {"specversion":"1.0","id":"{{Guid.CreateVersion7()}}","source":"urn:yaf:tests:catalog","type":"tests.catalog.session-published.v1",
            "time":"2026-12-13T09:00:00.000Z","datacontenttype":"application/json","yaftenant":"{{Guid.CreateVersion7()}}",
            "yafcorrelation":"{{Guid.CreateVersion7()}}","data":{"title":"Keynote"} }
            """;

        await producer.PublishAsync(new OutgoingMessage("id-1", "tests.catalog.session-published.v1", Encoding.UTF8.GetBytes(body)), ct);

        (await received.Task.WaitAsync(TimeSpan.FromSeconds(30), ct)).Should().Be("Keynote");
    }

    [Fact]
    public async Task Provision_DeclaresTheProducersExchangeOfABinding()
    {
        var ct = TestContext.Current.CancellationToken;
        var delivered = new TaskCompletionSource<IncomingMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        Subscribe(Spec("provisioned", TopologyMode.Provision, source: "conference.catalog"), (message, _) =>
        {
            delivered.TrySetResult(message);
            return ValueTask.FromResult(Settlement.Ack);
        });
        var channel = await ChannelAsync(ct);

        await channel.ExchangeDeclarePassiveAsync("conference.catalog.events", ct);
        await channel.BasicPublishAsync("conference.catalog.events", "conference.catalog.session-published.v1", "{}"u8.ToArray(), ct);

        (await delivered.Task.WaitAsync(TimeSpan.FromSeconds(30), ct)).Type.Should().Be("conference.catalog.session-published.v1");
    }

    // Validate checks only that exchanges and queues exist (owner's decision on #1592): AMQP 0-9-1 has no passive queue.bind.
    [Fact]
    public void Validate_MissingSourceExchange_FailsNamingIt()
    {
        var subscribe = () => Subscribe(Spec("no-source", TopologyMode.Validate, source: "absent.catalog"), (_, _) => ValueTask.FromResult(Settlement.Ack));

        subscribe.Should().Throw<InvalidOperationException>().WithMessage("*exchange absent.catalog.events *Validate*");
    }

    [Fact]
    public async Task None_DeclaresNothing()
    {
        var ct = TestContext.Current.CancellationToken;
        var channel = await ChannelAsync(ct);
        await channel.QueueDeclareAsync("conference.unmanaged", durable: true, exclusive: false, autoDelete: false, cancellationToken: ct);

        Subscribe(Spec("unmanaged", TopologyMode.None, source: "unmanaged.catalog"), (_, _) => ValueTask.FromResult(Settlement.Ack));

        var other = await ChannelAsync(ct);
        await FluentActions.Awaiting(() => channel.ExchangeDeclarePassiveAsync("unmanaged.catalog.events", ct))
            .Should().ThrowAsync<OperationInterruptedException>().Where(exception => exception.ShutdownReason!.ReplyCode == 404);
        await FluentActions.Awaiting(() => other.QueueDeclarePassiveAsync("conference.unmanaged.dead", ct))
            .Should().ThrowAsync<OperationInterruptedException>().Where(exception => exception.ShutdownReason!.ReplyCode == 404);
    }

    // RabbitMQ 4.4 fails a declaration with other values for any of these arguments (PRECONDITION_FAILED), so this one proves them; the
    // redeclaration of <queue>.dead proves it is a quorum queue too, as RabbitMqTopology declares it.
    [Fact]
    public async Task ServiceQueue_IsAQuorumQueueWithItsArguments()
    {
        var ct = TestContext.Current.CancellationToken;
        Subscribe(Spec("quorum", TopologyMode.Provision, ordered: true), (_, _) => ValueTask.FromResult(Settlement.Ack));
        var channel = await ChannelAsync(ct);

        await channel.QueueDeclareAsync("conference.quorum", durable: true, exclusive: false, autoDelete: false, new Dictionary<string, object?>
        {
            ["x-queue-type"] = "quorum",
            ["x-single-active-consumer"] = true,
            ["x-delivery-limit"] = 10,
            ["x-dead-letter-exchange"] = "",
            ["x-dead-letter-routing-key"] = "conference.quorum.dead",
            ["x-dead-letter-strategy"] = "at-least-once",
            ["x-overflow"] = "reject-publish",
        }, cancellationToken: ct);
        await channel.QueueDeclarePassiveAsync("conference.quorum.dead", ct);
        await channel.QueueDeclareAsync("conference.quorum.dead", durable: true, exclusive: false, autoDelete: false,
            new Dictionary<string, object?> { ["x-queue-type"] = "quorum" }, cancellationToken: ct);
    }

    [Fact]
    public async Task QueueWithOtherArguments_FailsNamingIt()
    {
        var ct = TestContext.Current.CancellationToken;
        var channel = await ChannelAsync(ct);
        await channel.QueueDeclareAsync("conference.classic", durable: true, exclusive: false, autoDelete: false, cancellationToken: ct);

        var subscribe = () => Subscribe(Spec("classic", TopologyMode.Provision), (_, _) => ValueTask.FromResult(Settlement.Ack));

        subscribe.Should().Throw<InvalidOperationException>().WithMessage("*queue conference.classic *Provision*");
    }

    [Fact]
    public async Task Subscribe_ReturnsAfterConsumeOk()
    {
        var ct = TestContext.Current.CancellationToken;

        Subscribe(Spec("consuming", TopologyMode.Provision), (_, _) => ValueTask.FromResult(Settlement.Ack));

        (await (await ChannelAsync(ct)).ConsumerCountAsync("conference.consuming", ct)).Should().Be(1);
    }

    // Stops and disposes the hosts, then disposes what the test opened, the last first.
    public async ValueTask DisposeAsync()
    {
        foreach (var host in _hosts)
        {
            await host.StopAsync().ConfigureAwait(false);
            host.Dispose();
        }

        while (_owned.TryPop(out var owned))
        {
            await owned.DisposeAsync().ConfigureAwait(false);
        }
    }

    // A subscription of conference.<service> to <source>.session-published.v1, from the exchange <source>.events.
    private static SubscriptionSpec Spec(string service, TopologyMode mode, bool ordered = false, string source = "shared.catalog") =>
        new($"conference.{service}", [$"{source}.events"], [$"{source}.session-published.v1"], 1, ordered) { Topology = mode };

    private static RabbitMqTransport Transport(RabbitMqConnection connection, string service, string app = "conference") =>
        new(connection, Options.Create(new MessagingOptions { App = app, Service = service, Transport = "RabbitMq" }),
            Options.Create(new RabbitMqTransportOptions()), TimeProvider.System);

    private void Subscribe(SubscriptionSpec spec, MessageHandler handler) => _owned.Push(Transport(Connect(), "subscriber").Subscribe(spec, handler));

    private RabbitMqConnection Connect()
    {
        var connection = new RabbitMqConnection(broker.ConnectionString, new FakeLogger<RabbitMqConnection>());
        _owned.Push(connection);
        return connection;
    }

    // A channel of the test's own connection.
    private async Task<IChannel> ChannelAsync(CancellationToken ct)
    {
        var connection = await new ConnectionFactory { Uri = new Uri(broker.ConnectionString) }.CreateConnectionAsync(ct).ConfigureAwait(false);
        _owned.Push(connection);
        var channel = await connection.CreateChannelAsync(cancellationToken: ct).ConfigureAwait(false);
        _owned.Push(channel);
        return channel;
    }

    // A started host of conference.<service> with the handler of this assembly, the internal transport under the key RabbitMq (T18 registers
    // it publicly), an inbox that takes every message and a fake unit of work.
    private async Task<TaskCompletionSource<string>> StartHostAsync(string service, CancellationToken ct, TopologyMode? mode = null)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Production });
        builder.Configuration.AddInMemoryCollection([
            KeyValuePair.Create("Messaging:App", (string?)"conference"),
            KeyValuePair.Create("Messaging:Service", (string?)service),
            KeyValuePair.Create("Messaging:Transport", (string?)"RabbitMq"),
        ]);
        if (mode is { } topology)
        {
            builder.Configuration["Messaging:Topology"] = topology.ToString();
        }

        var titles = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var inbox = new EveryMessageIsNew();
        builder.Services.AddYafApplication(_ => { });
        builder.Services.AddSingleton(titles).AddSingleton(Connect()).AddScoped<IUnitOfWork, FakeUnitOfWork>()
            .AddSingleton<IInboxStore>(inbox).AddSingleton<IDeadLetterStore>(inbox)
            .AddScoped(provider => new WatchSession(provider.GetRequiredService<TaskCompletionSource<string>>()));
        RabbitMqTransport.Register(builder.Services);
        builder.AddYafMessaging(messaging => messaging.AddHandlersFrom<RabbitMqSubscribeTests>().UseTransportFromConfiguration());
        var host = builder.Build();
        _hosts.Add(host);
        await host.StartAsync(ct).ConfigureAwait(false);
        return titles;
    }

    private sealed class EveryMessageIsNew : IInboxStore, IDeadLetterStore
    {
        public ValueTask<bool> TryRecordAsync(string consumer, MessageId messageId, CancellationToken ct) => ValueTask.FromResult(true);

        public ValueTask AddAsync(DeadLetteredMessage message, CancellationToken ct) => ValueTask.CompletedTask;
    }
}

[IntegrationEvent("tests.catalog.session-published", 1)]
internal sealed record SessionPublishedV1(string Title) : IIntegrationEvent;

[JsonSerializable(typeof(SessionPublishedV1))]
internal sealed partial class SessionEventsContext : JsonSerializerContext;

[Consumer("tests.session-watch")]
internal sealed class WatchSession(TaskCompletionSource<string> titles) : IIntegrationEventHandler<SessionPublishedV1>
{
    public ValueTask<Result> HandleAsync(SessionPublishedV1 e, MessageContext context, CancellationToken ct)
    {
        titles.TrySetResult(e.Title);
        return ValueTask.FromResult(Result.Success());
    }
}
