using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;
using YAF.Application.Telemetry;
using YAF.Infrastructure.Messaging;
using YAF.Infrastructure.Messaging.Transports;
using YAF.Messaging.RabbitMq;
using YAF.Testing;
using YAF.Testing.Integration;

namespace Messaging.RabbitMq.Tests;

// 06 §4 step 5, §6 (settlement), §6.1 (retry in place, dead letter to <queue>.dead); plan 0028, T15, Q5, deviation 2. Each test has a queue of
// its own. The consuming channel hands one delivery at a time to the handler, so once a later message is in the handler the earlier one is
// settled; closing the channel returns every unsettled delivery at once.
// SettlementOnABrokenChannel_IsLoggedByType watches the process-wide TaskScheduler.UnobservedTaskException, so a fault of another test
// finalised while it runs could fail it: this class is a collection of its own that never runs in parallel with another test. It defines
// that collection itself, as ErrorCatalogStartupTests does: a separate definition class must be public, which CA1515 refuses in a test project.
[CollectionDefinition(DisableParallelization = true)]
[Collection<RabbitMqSubscriptionTests>]
[Trait("Category", "Docker")]
[Trait("Category", "Broker:RabbitMq")]
public sealed class RabbitMqSubscriptionTests(YafRabbitMqFixture broker) : IClassFixture<YafRabbitMqFixture>, IAsyncDisposable
{
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(30);

    private readonly Stack<IAsyncDisposable> _owned = new();
    private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private IChannel? _channel;

    // The retry waits with Task.Delay on TimeProvider.System, whose timer counts whole milliseconds of Environment.TickCount64 (plan 0034,
    // research §1). Stopwatch is finer and can see such a wait end up to a millisecond early (#1721), so the wait is measured on the timer's clock.
    [Fact]
    public async Task Retry_DeliversAgainAfterTheRetryDelay_WithTheCountRaised()
    {
        var ct = TestContext.Current.CancellationToken;
        var delay = TimeSpan.FromMilliseconds(500);
        var deliveries = new ConcurrentQueue<(int Count, long At)>();
        Subscribe("retry", (message, _) =>
        {
            deliveries.Enqueue((message.DeliveryCount, Environment.TickCount64));
            return ValueTask.FromResult(deliveries.Count == 1 ? Settlement.Retry : Settlement.Ack);
        }, retryDelay: delay);

        await PublishAsync("conference.retry", "a", ct);
        await Eventually.Async(() => Task.FromResult(deliveries.Should().HaveCount(2)), s_timeout, ct);

        var (first, second) = (deliveries.First(), deliveries.Last());
        (first.Count, second.Count).Should().Be((1, 2));
        TimeSpan.FromMilliseconds(second.At - first.At).Should().BeGreaterThanOrEqualTo(delay);
    }

    // The retry's wait and the delivery's time come from the host's clock (src/AGENTS.md; plan 0030 items 45, 48). The fake clock moves in steps
    // of ten seconds until the message comes again, which on that clock is at least RetryDelay after the first delivery.
    [Fact]
    public async Task Retry_WaitsForTheHostsClock()
    {
        var ct = TestContext.Current.CancellationToken;
        var clock = new TestClock();
        var start = clock.Now;
        var deliveries = new ConcurrentQueue<(DateTimeOffset EnqueuedAt, DateTimeOffset HandledAt)>();
        Subscribe("clock", (message, _) =>
        {
            deliveries.Enqueue((message.EnqueuedAt, clock.Now));
            return ValueTask.FromResult(deliveries.Count == 1 ? Settlement.Retry : Settlement.Ack);
        }, retryDelay: TimeSpan.FromMinutes(1), clock: clock.TimeProvider);
        await PublishAsync("conference.clock", "a", ct);
        await Eventually.Async(() => Task.FromResult(deliveries.Should().ContainSingle()), s_timeout, ct);

        await Eventually.Async(() =>
        {
            clock.Advance(TimeSpan.FromSeconds(10));
            return Task.FromResult(deliveries.Should().HaveCount(2));
        }, s_timeout, ct);

        var (first, second) = (deliveries.First(), deliveries.Last());
        (first.EnqueuedAt, second.EnqueuedAt).Should().Be((start, start));
        (second.HandledAt - first.HandledAt).Should().BeGreaterThanOrEqualTo(TimeSpan.FromMinutes(1));
    }

    [Fact]
    public async Task Ack_RemovesTheMessage()
    {
        var ct = TestContext.Current.CancellationToken;
        var subscription = SubscribeHoldingB("ack", Settlement.Ack, out var holding);
        await PublishAsync("conference.ack", "a", ct);
        await PublishAsync("conference.ack", "b", ct);
        await holding.Task.WaitAsync(s_timeout, ct);

        await subscription.DisposeAsync();

        (await ReturnedAsync("conference.ack", ct)).Should().Be(1);
    }

    [Fact]
    public async Task DeadLetter_PublishesToTheDeadQueueWithTheReason_ThenAcknowledges()
    {
        var ct = TestContext.Current.CancellationToken;
        var subscription = SubscribeHoldingB("poison", Settlement.DeadLetter("Tests.Poison"), out var holding);
        await PublishAsync("conference.poison", "a", ct);
        await PublishAsync("conference.poison", "b", ct);
        await holding.Task.WaitAsync(s_timeout, ct);

        await subscription.DisposeAsync();

        (await DeadAsync("conference.poison", ct)).Should().Be(("a", "Tests.Poison"));
        (await ReturnedAsync("conference.poison", ct)).Should().Be(1);
    }

    [Fact]
    public async Task AtMaxDeliveries_TheMessageIsDeadLettered()
    {
        var ct = TestContext.Current.CancellationToken;
        var counts = new ConcurrentQueue<int>();
        Subscribe("exhausted", (message, _) =>
        {
            counts.Enqueue(message.DeliveryCount);
            return ValueTask.FromResult(Settlement.Retry);
        }, maxDeliveries: 3);

        await PublishAsync("conference.exhausted", "a", ct);

        (await DeadAsync("conference.exhausted", ct)).Should().Be(("a", "Messaging:RabbitMq:MaxDeliveries"));
        counts.Should().Equal(1, 2, 3);
    }

    // The broker raises x-delivery-count when a closed channel returns the delivery; the next subscription counts on from it.
    [Fact]
    public async Task RedeliveryAfterAClosedChannel_CountsFromXDeliveryCount()
    {
        var ct = TestContext.Current.CancellationToken;
        var first = SubscribeHoldingB("reopened", Settlement.Ack, out var holding);
        await PublishAsync("conference.reopened", "b", ct);
        await holding.Task.WaitAsync(s_timeout, ct);
        await first.DisposeAsync();
        var count = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);

        Subscribe("reopened", (message, _) =>
        {
            count.TrySetResult(message.DeliveryCount);
            return ValueTask.FromResult(Settlement.Ack);
        });

        (await count.Task.WaitAsync(s_timeout, ct)).Should().Be(2);
    }

    [Fact]
    public async Task Prefetch_IsMaxConcurrency()
    {
        var ct = TestContext.Current.CancellationToken;
        Subscribe("prefetch", async (_, stopping) =>
        {
            await _release.Task.WaitAsync(stopping).ConfigureAwait(false);
            return Settlement.Ack;
        }, maxConcurrency: 2);

        foreach (var id in new[] { "a", "b", "c", "d", "e" })
        {
            await PublishAsync("conference.prefetch", id, ct);
        }

        var channel = await ChannelAsync(ct);
        await Eventually.Async(
            async () => (await channel.QueueDeclarePassiveAsync("conference.prefetch", ct).ConfigureAwait(false)).MessageCount.Should().Be(3u),
            s_timeout, ct);
    }

    // Plan 0030, T10 (item 57): the broker's channel closes while the handler holds a message, and its acknowledgement fails. The failure is
    // logged once, by type and queue, and no task faults unobserved. A fault of the client's family (OperationInterruptedException and
    // AlreadyClosedException) that no one observes would reach TaskScheduler.UnobservedTaskException once its task is finalized; the test
    // abandons a faulted task of its own after the disposal and collects until the event has reported it, so the subscription's tasks,
    // finished before, have been finalized by then too.
    [Fact]
    public async Task SettlementOnABrokenChannel_IsLoggedByType()
    {
        var ct = TestContext.Current.CancellationToken;
        var unobserved = new ConcurrentQueue<AggregateException>();
        void Record(object? sender, UnobservedTaskExceptionEventArgs args) => unobserved.Enqueue(args.Exception);
        TaskScheduler.UnobservedTaskException += Record;
        try
        {
            var logs = new FakeLogCollector();
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var subscription = (RabbitMqSubscription)Subscribe("broken", async (_, _) =>
            {
                entered.TrySetResult();
                await _release.Task.ConfigureAwait(false);
                return Settlement.Ack;
            }, disposedByTheTest: true, logs: logs);
            await PublishAsync("conference.broken", "a", ct);
            await entered.Task.WaitAsync(s_timeout, ct);

            await subscription.Channel.CloseAsync(ct);
            _release.SetResult();
            await Eventually.Async(
                () => Task.FromResult(logs.GetSnapshot().Should().Contain(log => log.Id.Id == TelemetryCatalog.BrokerSettlementFailed)), s_timeout, ct);
            await subscription.DisposeAsync().AsTask().WaitAsync(s_timeout, ct);

            var failed = logs.GetSnapshot().Should().ContainSingle(log => log.Id.Id == TelemetryCatalog.BrokerSettlementFailed).Subject;
            failed.Id.Name.Should().Be(nameof(TelemetryCatalog.BrokerSettlementFailed));
            failed.Level.Should().Be(LogLevel.Warning);
            failed.Message.Should().Contain(typeof(AlreadyClosedException).FullName).And.Contain("conference.broken");
            (await ReturnedAsync("conference.broken", ct)).Should().Be(1u);

            var marker = new InvalidOperationException("The test's own unobserved fault.");
            Abandon(marker);
            await Eventually.Async(() =>
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                return Task.FromResult(unobserved.SelectMany(fault => fault.InnerExceptions).Should().Contain(marker));
            }, s_timeout, ct);
            unobserved.SelectMany(fault => fault.Flatten().InnerExceptions).OfType<OperationInterruptedException>().Should().BeEmpty();
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= Record;
        }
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

    // Faults a task no one observes; not inlined, so that nothing on the test's stack keeps it.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Abandon(Exception fault) => _ = Task.FromException(fault);

    // A subscription that settles message a as given, and holds message b in its handler until it stops or the test ends.
    private IAsyncDisposable SubscribeHoldingB(string service, Settlement settlement, out TaskCompletionSource holding)
    {
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        holding = held;
        return Subscribe(service, async (message, stopping) =>
        {
            if (message.Id != "b")
            {
                return settlement;
            }

            held.TrySetResult();
            await _release.Task.WaitAsync(stopping).ConfigureAwait(false);
            return Settlement.Ack;
        }, disposedByTheTest: true);
    }

    // A subscription the test disposes itself is not disposed again.
    private IAsyncDisposable Subscribe(string service, MessageHandler handler, int maxConcurrency = 1, int maxDeliveries = 10, TimeSpan? retryDelay = null,
        bool disposedByTheTest = false, TimeProvider? clock = null, FakeLogCollector? logs = null)
    {
        var transport = new RabbitMqTransport(Connect(logs), Options.Create(new MessagingOptions { App = "conference", Service = service, Transport = "RabbitMq" }),
            Options.Create(new RabbitMqTransportOptions { MaxDeliveries = maxDeliveries, RetryDelay = retryDelay ?? TimeSpan.FromMilliseconds(10) }),
            clock ?? TimeProvider.System);
        var spec = new SubscriptionSpec($"conference.{service}", ["settle.catalog.events"], ["settle.catalog.session-published.v1"], maxConcurrency, false);
        var subscription = transport.Subscribe(spec, handler);
        if (!disposedByTheTest)
        {
            _owned.Push(subscription);
        }

        return subscription;
    }

    private RabbitMqConnection Connect(FakeLogCollector? logs = null)
    {
        var connection = new RabbitMqConnection(broker.ConnectionString, new FakeLogger<RabbitMqConnection>(logs ?? new FakeLogCollector()));
        _owned.Push(connection);
        return connection;
    }

    // Publishes message <id> straight to the queue, through the default exchange.
    private async Task PublishAsync(string queue, string id, CancellationToken ct)
    {
        var channel = await ChannelAsync(ct).ConfigureAwait(false);
        var properties = new BasicProperties { MessageId = id, Type = "settle.catalog.session-published.v1", Persistent = true };
        await channel.BasicPublishAsync("", queue, mandatory: true, properties, "{}"u8.ToArray(), ct).ConfigureAwait(false);
    }

    // How many messages a closed channel returned to the queue: they come back at once.
    private async Task<uint> ReturnedAsync(string queue, CancellationToken ct)
    {
        var channel = await ChannelAsync(ct).ConfigureAwait(false);
        uint ready = 0;
        await Eventually.Async(
            async () => (ready = (await channel.QueueDeclarePassiveAsync(queue, ct).ConfigureAwait(false)).MessageCount).Should().BePositive(),
            s_timeout, ct).ConfigureAwait(false);
        return ready;
    }

    // The one message of <queue>.dead: its id and its reason.
    private async Task<(string? Id, string Reason)> DeadAsync(string queue, CancellationToken ct)
    {
        var channel = await ChannelAsync(ct).ConfigureAwait(false);
        BasicGetResult? dead = null;
        await Eventually.Async(async () => (dead = await channel.BasicGetAsync($"{queue}.dead", autoAck: true, ct).ConfigureAwait(false)).Should().NotBeNull(),
            s_timeout, ct).ConfigureAwait(false);
        (await channel.QueueDeclarePassiveAsync($"{queue}.dead", ct).ConfigureAwait(false)).MessageCount.Should().Be(0u);
        var reason = (byte[])dead!.BasicProperties.Headers!["yaf-dead-letter-reason"]!;
        return (dead.BasicProperties.MessageId, Encoding.UTF8.GetString(reason));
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
