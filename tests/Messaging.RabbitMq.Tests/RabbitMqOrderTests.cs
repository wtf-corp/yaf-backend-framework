using System.Collections.Concurrent;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using YAF.Infrastructure.Messaging;
using YAF.Infrastructure.Messaging.Transports;
using YAF.Messaging.RabbitMq;
using YAF.Testing.Integration;

namespace Messaging.RabbitMq.Tests;

// 06 §4 (ordering), §6.1 as amended (partition key by single active consumer, retry in place); plan 0029 Q1 (the key is <tenant>:<key>);
// plan 0028, T16, Q5. An ordered subscription handles one message of a key at a time, in queue order, and other keys up to MaxConcurrency;
// its prefetch is four times MaxConcurrency. Each test has a queue of its own; messages go straight to it with the header yaf-partition.
[Trait("Category", "Docker")]
[Trait("Category", "Broker:RabbitMq")]
public sealed class RabbitMqOrderTests(YafRabbitMqFixture broker) : IClassFixture<YafRabbitMqFixture>, IAsyncDisposable
{
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(30);

    // Long enough that the other keys are handled while a retry waits.
    private static readonly TimeSpan s_retryDelay = TimeSpan.FromSeconds(3);

    private readonly Stack<IAsyncDisposable> _owned = new();
    private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ConcurrentQueue<string> _handled = new();
    private readonly Lock _gate = new();
    private int _running;
    private int _mostAtOnce;
    private IChannel? _channel;

    [Fact]
    public async Task MessagesOfOneKey_AreHandledInOrder_ThroughARetry()
    {
        var ct = TestContext.Current.CancellationToken;
        Subscribe("in-order", async (message, _) =>
        {
            Enter();
            await Task.Yield();
            Leave();
            return Handle(message, retryFirstOf: "k2");
        }, maxConcurrency: 4, retryDelay: TimeSpan.FromMilliseconds(300));

        await PublishAsync("in-order", "tenant-1:k", ["k1", "k2", "k3", "k4", "k5"], ct);
        await Eventually.Async(() => Task.FromResult(_handled.Should().HaveCount(6)), s_timeout, ct);

        _handled.Should().Equal("k1#1", "k2#1", "k2#2", "k3#1", "k4#1", "k5#1");
        _mostAtOnce.Should().Be(1);
    }

    // Fewer messages of the held key than the prefetch window (8): the other key's messages are delivered and handled during the retry.
    [Fact]
    public async Task OtherKeys_GoOnWhileOneIsRetried()
    {
        var ct = TestContext.Current.CancellationToken;
        Subscribe("other-keys", (message, _) => ValueTask.FromResult(Handle(message, retryFirstOf: "a1")), maxConcurrency: 2, retryDelay: s_retryDelay);

        await PublishAsync("other-keys", "tenant-1:a", ["a1", "a2"], ct);
        await PublishAsync("other-keys", "tenant-1:b", ["b1", "b2", "b3"], ct);
        await Eventually.Async(() => Task.FromResult(_handled.Should().HaveCount(6)), s_timeout, ct);

        _handled.TakeWhile(entry => entry != "a1#2").Should().Contain(["b1#1", "b2#1", "b3#1"]).And.NotContain("a2#1");
        _handled.Where(entry => entry[0] == 'a').Should().Equal("a1#1", "a1#2", "a2#1");
        _handled.Where(entry => entry[0] == 'b').Should().Equal("b1#1", "b2#1", "b3#1");
    }

    // Eight messages of the held key fill the window of 8: the other key's message is not delivered until the retry has settled, and then it is.
    [Fact]
    public async Task HeldKeyFillingThePrefetch_HoldsOtherKeysOnlyUntilItsRetry()
    {
        var ct = TestContext.Current.CancellationToken;
        Subscribe("filled", (message, _) => ValueTask.FromResult(Handle(message, retryFirstOf: "a1")), maxConcurrency: 2, retryDelay: s_retryDelay);

        await PublishAsync("filled", "tenant-1:a", ["a1", "a2", "a3", "a4", "a5", "a6", "a7", "a8"], ct);
        await PublishAsync("filled", "tenant-1:b", ["b1"], ct);
        await Eventually.Async(() => Task.FromResult(_handled.Should().HaveCount(10)), s_timeout, ct);

        _handled.TakeWhile(entry => entry != "a1#2").Should().Equal("a1#1");
        _handled.Where(entry => entry[0] == 'a').Should().Equal("a1#1", "a1#2", "a2#1", "a3#1", "a4#1", "a5#1", "a6#1", "a7#1", "a8#1");
    }

    [Fact]
    public async Task OrderedPrefetch_IsFourTimesMaxConcurrency()
    {
        var ct = TestContext.Current.CancellationToken;
        Subscribe("ordered-prefetch", async (_, stopping) =>
        {
            await _release.Task.WaitAsync(stopping).ConfigureAwait(false);
            return Settlement.Ack;
        }, maxConcurrency: 2);

        for (var i = 0; i < 10; i++)
        {
            await PublishAsync("ordered-prefetch", $"tenant-1:k{i}", [$"m{i}"], ct);
        }

        var channel = await ChannelAsync(ct);
        await Eventually.Async(
            async () => (await channel.QueueDeclarePassiveAsync("conference.ordered-prefetch", ct).ConfigureAwait(false)).MessageCount.Should().Be(2u),
            s_timeout, ct);
    }

    // The relay gives <tenant id>:<key>, so one key of two tenants is two keys. Tenant 2's message is published only once t1-1 is
    // recorded and held, so the test asserts no order between the two keys' handlers.
    [Fact]
    public async Task KeysOfTwoTenants_DoNotWaitForEachOther()
    {
        var ct = TestContext.Current.CancellationToken;
        Subscribe("tenants", async (message, stopping) =>
        {
            var settlement = Handle(message, retryFirstOf: "none");
            if (message.Id == "t1-1")
            {
                await _release.Task.WaitAsync(stopping).ConfigureAwait(false);
            }

            return settlement;
        }, maxConcurrency: 2);

        await PublishAsync("tenants", "tenant-1:k", ["t1-1", "t1-2"], ct);
        await Eventually.Async(() => Task.FromResult(_handled.Should().Contain("t1-1#1")), s_timeout, ct);
        await PublishAsync("tenants", "tenant-2:k", ["t2-1"], ct);
        await Eventually.Async(() => Task.FromResult(_handled.Should().Contain("t2-1#1")), s_timeout, ct);

        _handled.Should().NotContain("t1-2#1");
        _release.TrySetResult();
        await Eventually.Async(() => Task.FromResult(_handled.Should().Contain("t1-2#1")), s_timeout, ct);
    }

    // The queue of an ordered subscription has x-single-active-consumer: the second subscription takes over only when the first stops.
    [Fact]
    public async Task TwoSubscriptionsOfOneQueue_OnlyOneIsActive()
    {
        var ct = TestContext.Current.CancellationToken;
        var first = Subscribe("single-active", (message, _) => Record("first", message), maxConcurrency: 4, disposedByTheTest: true);
        Subscribe("single-active", (message, _) => Record("second", message), maxConcurrency: 4);

        for (var i = 0; i < 4; i++)
        {
            await PublishAsync("single-active", $"tenant-1:k{i}", [$"m{i}"], ct);
        }

        await Eventually.Async(() => Task.FromResult(_handled.Should().HaveCount(4)), s_timeout, ct);
        _handled.Should().OnlyContain(entry => entry.StartsWith("first:", StringComparison.Ordinal));

        await first.DisposeAsync();
        await PublishAsync("single-active", "tenant-1:k9", ["m9"], ct);
        await Eventually.Async(() => Task.FromResult(_handled.Should().Contain("second:m9")), s_timeout, ct);
    }

    // Releases the handlers held, then disposes what the test opened, the last first.
    public async ValueTask DisposeAsync()
    {
        _release.TrySetResult();
        while (_owned.TryPop(out var owned))
        {
            await owned.DisposeAsync().ConfigureAwait(false);
        }
    }

    // Records <id>#<delivery count>; the first delivery of message retryFirstOf is retried, every other one acknowledged.
    private Settlement Handle(IncomingMessage message, string retryFirstOf)
    {
        _handled.Enqueue($"{message.Id}#{message.DeliveryCount}");
        return message.Id == retryFirstOf && message.DeliveryCount == 1 ? Settlement.Retry : Settlement.Ack;
    }

    private ValueTask<Settlement> Record(string subscription, IncomingMessage message)
    {
        _handled.Enqueue($"{subscription}:{message.Id}");
        return ValueTask.FromResult(Settlement.Ack);
    }

    private void Enter()
    {
        lock (_gate)
        {
            _mostAtOnce = Math.Max(_mostAtOnce, ++_running);
        }
    }

    private void Leave()
    {
        lock (_gate)
        {
            _running--;
        }
    }

    // An ordered subscription; one the test disposes itself is not disposed again.
    private IAsyncDisposable Subscribe(string service, MessageHandler handler, int maxConcurrency, TimeSpan? retryDelay = null, bool disposedByTheTest = false)
    {
        var transport = new RabbitMqTransport(Connect(), Options.Create(new MessagingOptions { App = "conference", Service = service, Transport = "RabbitMq" }),
            Options.Create(new RabbitMqTransportOptions { RetryDelay = retryDelay ?? TimeSpan.FromMilliseconds(10) }), TimeProvider.System);
        var spec = new SubscriptionSpec($"conference.{service}", ["order.catalog.events"], ["order.catalog.session-published.v1"], maxConcurrency, true);
        var subscription = transport.Subscribe(spec, handler);
        if (!disposedByTheTest)
        {
            _owned.Push(subscription);
        }

        return subscription;
    }

    private RabbitMqConnection Connect()
    {
        var connection = new RabbitMqConnection(broker.ConnectionString, new FakeLogger<RabbitMqConnection>());
        _owned.Push(connection);
        return connection;
    }

    // Publishes the messages, in this order, straight to the service's queue through the default exchange, each confirmed before the next.
    private async Task PublishAsync(string service, string key, string[] ids, CancellationToken ct)
    {
        var channel = await ChannelAsync(ct).ConfigureAwait(false);
        foreach (var id in ids)
        {
            var properties = new BasicProperties
            {
                MessageId = id,
                Type = "order.catalog.session-published.v1",
                Persistent = true,
                Headers = new Dictionary<string, object?>(StringComparer.Ordinal) { ["yaf-partition"] = key },
            };
            await channel.BasicPublishAsync("", $"conference.{service}", mandatory: true, properties, "{}"u8.ToArray(), ct).ConfigureAwait(false);
        }
    }

    // The channel of the test's own connection, with publisher confirmations.
    private async Task<IChannel> ChannelAsync(CancellationToken ct)
    {
        if (_channel is not null)
        {
            return _channel;
        }

        var connection = await new ConnectionFactory { Uri = new Uri(broker.ConnectionString) }.CreateConnectionAsync(ct).ConfigureAwait(false);
        _owned.Push(connection);
        _channel = await connection.CreateChannelAsync(new CreateChannelOptions(true, true), ct).ConfigureAwait(false);
        _owned.Push(_channel);
        return _channel;
    }
}
