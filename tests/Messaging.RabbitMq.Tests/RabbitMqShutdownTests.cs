using System.Collections.Concurrent;
using System.Text;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using YAF.Infrastructure.Messaging;
using YAF.Infrastructure.Messaging.Transports;
using YAF.Messaging.RabbitMq;
using YAF.Testing.Integration;

namespace Messaging.RabbitMq.Tests;

// 06 §7 as amended, 18 §2 item (ii); plan 0028, T17: a subscription's disposal stops new deliveries, waits until each handler in flight has
// returned and its settlement is recorded, then closes the channel, which returns the rest to the queue. Each test has a queue of its own and
// an ordered subscription on one key, so that a later message waits in the subscription while the first is handled.
[Trait("Category", "Docker")]
[Trait("Category", "Broker:RabbitMq")]
public sealed class RabbitMqShutdownTests(YafRabbitMqFixture broker) : IClassFixture<YafRabbitMqFixture>, IAsyncDisposable
{
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(30);

    // How long a disposal must stay open while a handler holds it.
    private static readonly TimeSpan s_held = TimeSpan.FromSeconds(1);

    private readonly Stack<IAsyncDisposable> _owned = new();
    private readonly TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private IChannel? _channel;

    [Fact]
    public async Task Dispose_WaitsForTheHandlerInFlight_ThenReturnsTheRest()
    {
        var ct = TestContext.Current.CancellationToken;
        var first = Subscribe("drain", HoldingA(Settlement.Ack));
        await PublishAsync("conference.drain", ["a", "b"], ct);
        await _entered.Task.WaitAsync(s_timeout, ct);

        var disposing = first.DisposeAsync().AsTask();
        await Task.Delay(s_held, ct);
        disposing.IsCompleted.Should().BeFalse("the handler of a is still in flight");
        _release.SetResult();
        await disposing.WaitAsync(s_timeout, ct);

        (await NextAsync("drain", ct)).Should().Equal(("b", 2));
        (await CountAsync("conference.drain.dead", ct)).Should().Be(0u);
    }

    [Fact]
    public async Task Dispose_ReturnsAfterTheLastSettlementIsRecorded()
    {
        var ct = TestContext.Current.CancellationToken;
        var subscription = Subscribe("recorded", HoldingA(Settlement.DeadLetter("Tests.Stopped")));
        await PublishAsync("conference.recorded", ["a"], ct);
        await _entered.Task.WaitAsync(s_timeout, ct);

        var disposing = subscription.DisposeAsync().AsTask();
        _release.SetResult();
        await disposing.WaitAsync(s_timeout, ct);

        (await CountAsync("conference.recorded.dead", ct)).Should().Be(1u);
        (await CountAsync("conference.recorded", ct)).Should().Be(0u);
        await subscription.DisposeAsync().AsTask().WaitAsync(s_timeout, ct);
    }

    // The retry's wait is cancelled by the stop: the message is neither handled again here nor dead-lettered, but returned.
    [Fact]
    public async Task RetryWaitingWhenStopped_IsReturned()
    {
        var ct = TestContext.Current.CancellationToken;
        var handled = 0;
        var subscription = Subscribe("retry-stopped", (_, _) =>
        {
            Interlocked.Increment(ref handled);
            _entered.TrySetResult();
            return ValueTask.FromResult(Settlement.Retry);
        }, retryDelay: TimeSpan.FromMinutes(5));
        await PublishAsync("conference.retry-stopped", ["a"], ct);
        await _entered.Task.WaitAsync(s_timeout, ct);

        await subscription.DisposeAsync().AsTask().WaitAsync(s_timeout, ct);

        handled.Should().Be(1);
        (await NextAsync("retry-stopped", ct)).Should().Equal(("a", 2));
        (await CountAsync("conference.retry-stopped.dead", ct)).Should().Be(0u);
    }

    // The handler is asked to stop, ignores it, and holds the disposal until it returns; its settlement is then recorded.
    [Fact]
    public async Task HandlerIgnoringCancellation_HoldsTheDisposal()
    {
        var ct = TestContext.Current.CancellationToken;
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var subscription = Subscribe("ignoring", async (_, stopping) =>
        {
            using var registration = stopping.Register(asked.SetResult);
            _entered.TrySetResult();
            await _release.Task.ConfigureAwait(false);
            return Settlement.Ack;
        });
        await PublishAsync("conference.ignoring", ["a"], ct);
        await _entered.Task.WaitAsync(s_timeout, ct);

        var disposing = subscription.DisposeAsync().AsTask();
        await asked.Task.WaitAsync(s_timeout, ct);
        await Task.Delay(s_held, ct);
        disposing.IsCompleted.Should().BeFalse("the handler ignores the cancellation");
        _release.SetResult();
        await disposing.WaitAsync(s_timeout, ct);

        (await CountAsync("conference.ignoring", ct)).Should().Be(0u);
    }

    // Plan 0030, T10 (item 59): the cancel is best effort. One that times out still lets the disposal wait for the handler of a, close the
    // channel, and return b to the queue.
    [Fact]
    public async Task CancelThatFails_StillDrainsAndCloses()
    {
        var ct = TestContext.Current.CancellationToken;
        var subscription = (RabbitMqSubscription)Subscribe("cancel-fails", HoldingA(Settlement.Ack));
        subscription.BeforeCancel = () => throw new TimeoutException();
        await PublishAsync("conference.cancel-fails", ["a", "b"], ct);
        await _entered.Task.WaitAsync(s_timeout, ct);

        var disposing = subscription.DisposeAsync().AsTask();
        await Task.Delay(s_held, ct);
        disposing.IsCompleted.Should().BeFalse("the handler of a is still in flight");
        _release.SetResult();
        await disposing.WaitAsync(s_timeout, ct);

        subscription.Channel.IsOpen.Should().BeFalse();
        (await NextAsync("cancel-fails", ct)).Should().Equal(("b", 2));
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

    // Holds message a in its handler, ignoring the stop, until the test releases it, then settles it as given; any other message is acknowledged.
    private MessageHandler HoldingA(Settlement settlement) => async (message, _) =>
    {
        if (message.Id != "a")
        {
            return Settlement.Ack;
        }

        _entered.TrySetResult();
        await _release.Task.ConfigureAwait(false);
        return settlement;
    };

    // An ordered subscription the test disposes itself; its connection is the test's to dispose.
    private IAsyncDisposable Subscribe(string service, MessageHandler handler, TimeSpan? retryDelay = null)
    {
        var transport = new RabbitMqTransport(Connect(), Options.Create(new MessagingOptions { App = "conference", Service = service, Transport = "RabbitMq" }),
            Options.Create(new RabbitMqTransportOptions { RetryDelay = retryDelay ?? TimeSpan.FromMilliseconds(10) }), TimeProvider.System);
        var spec = new SubscriptionSpec($"conference.{service}", ["stop.catalog.events"], ["stop.catalog.session-published.v1"], 1, ordered: true);
        return transport.Subscribe(spec, handler);
    }

    private RabbitMqConnection Connect()
    {
        var connection = new RabbitMqConnection(broker.ConnectionString, new FakeLogger<RabbitMqConnection>());
        _owned.Push(connection);
        return connection;
    }

    // The next subscription on the queue: the id and delivery count of each message it receives, once the queue is empty.
    private async Task<IReadOnlyList<(string Id, int Count)>> NextAsync(string service, CancellationToken ct)
    {
        var received = new ConcurrentQueue<(string Id, int Count)>();
        var next = Subscribe(service, (message, _) =>
        {
            received.Enqueue((message.Id, message.DeliveryCount));
            return ValueTask.FromResult(Settlement.Ack);
        });
        _owned.Push(next);
        await Eventually.Async(() => Task.FromResult(received.Should().NotBeEmpty()), s_timeout, ct).ConfigureAwait(false);
        await next.DisposeAsync().ConfigureAwait(false);
        (await CountAsync($"conference.{service}", ct).ConfigureAwait(false)).Should().Be(0u);
        return [.. received];
    }

    // Publishes the messages straight to the queue, in order, all with one partition key.
    private async Task PublishAsync(string queue, string[] ids, CancellationToken ct)
    {
        var channel = await ChannelAsync(ct).ConfigureAwait(false);
        foreach (var id in ids)
        {
            var properties = new BasicProperties
            {
                MessageId = id,
                Type = "stop.catalog.session-published.v1",
                Persistent = true,
                Headers = new Dictionary<string, object?> { ["yaf-partition"] = Encoding.UTF8.GetBytes("tenant-1:k") },
            };
            await channel.BasicPublishAsync("", queue, mandatory: true, properties, "{}"u8.ToArray(), ct).ConfigureAwait(false);
        }
    }

    private async Task<uint> CountAsync(string queue, CancellationToken ct) =>
        (await (await ChannelAsync(ct).ConfigureAwait(false)).QueueDeclarePassiveAsync(queue, ct).ConfigureAwait(false)).MessageCount;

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
