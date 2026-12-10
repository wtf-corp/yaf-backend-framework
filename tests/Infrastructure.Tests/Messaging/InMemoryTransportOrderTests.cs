using System.Collections.Concurrent;
using Microsoft.Extensions.Options;
using YAF.Infrastructure.Messaging;
using YAF.Infrastructure.Messaging.InMemory;
using YAF.Infrastructure.Messaging.Transports;
using YAF.Testing;

namespace Infrastructure.Tests.Messaging;

// 06 §6.1 (column In-memory: partition key, dedup id and delay honoured), §6.2 (graceful shutdown) and §7 (MaxConcurrency, one per key when
// ordered); plan 0027, T62.
public sealed class InMemoryTransportOrderTests
{
    private const string Queue = "conference.registrations";
    private const string Topic = "conference.catalog.events";
    private const string Type = "tests.room-booked.v1";
    private static readonly TimeSpan s_guard = TimeSpan.FromSeconds(30);

    private readonly TestClock _clock = new();
    private readonly ConcurrentQueue<(string Id, int DeliveryCount)> _received = new();

    [Fact]
    public async Task MessagesOfOneKey_AreHandledInOrderOneAtATime()
    {
        var transport = await ProvisionedAsync().ConfigureAwait(true);
        var release = Signal();
        var probe = Signal();
        var firstStarted = Signal();
        var running = 0;
        var mostAtOnce = 0;
        await using var subscription = transport.Subscribe(Spec(maxConcurrency: 4, ordered: true), async (message, _) =>
        {
            _received.Enqueue((message.Id, message.DeliveryCount));
            if (message.PartitionKey == "other")
            {
                probe.SetResult();
                return Settlement.Ack;
            }

            var now = Interlocked.Increment(ref running);
            InterlockedMax(ref mostAtOnce, now);
            if (message.Id == "k1")
            {
                firstStarted.SetResult();
                await release.Task.ConfigureAwait(false);
            }

            Interlocked.Decrement(ref running);
            return Settlement.Ack;
        });

        await PublishAsync(transport, Message("k1", key: "k")).ConfigureAwait(true);
        await firstStarted.Task.WaitAsync(s_guard, Ct).ConfigureAwait(true);
        await PublishAsync(transport, Message("k2", key: "k"), Message("k3", key: "k"), Message("x", key: "other")).ConfigureAwait(true);
        await probe.Task.WaitAsync(s_guard, Ct).ConfigureAwait(true);
        var whileFirstRan = _received.Select(entry => entry.Id).ToList();
        release.SetResult();
        await transport.WaitForIdleAsync(Ct).ConfigureAwait(true);

        whileFirstRan.Should().Equal("k1", "x");
        _received.Select(entry => entry.Id).Where(id => id != "x").Should().Equal("k1", "k2", "k3");
        mostAtOnce.Should().Be(1);
    }

    [Fact]
    public async Task MessagesOfDifferentKeys_RunSideBySide()
    {
        var transport = await ProvisionedAsync().ConfigureAwait(true);
        var secondStarted = Signal();
        await using var subscription = transport.Subscribe(Spec(maxConcurrency: 2, ordered: true), async (message, _) =>
        {
            _received.Enqueue((message.Id, message.DeliveryCount));
            if (message.Id == "a1")
            {
                await secondStarted.Task.WaitAsync(s_guard, CancellationToken.None).ConfigureAwait(false);
            }
            else
            {
                secondStarted.SetResult();
            }

            return Settlement.Ack;
        });

        await PublishAsync(transport, Message("a1", key: "a"), Message("b1", key: "b")).ConfigureAwait(true);
        await transport.WaitForIdleAsync(Ct).ConfigureAwait(true);

        secondStarted.Task.IsCompletedSuccessfully.Should().BeTrue();
        _received.Select(entry => entry.Id).Should().BeEquivalentTo("a1", "b1");
    }

    [Fact]
    public async Task NotBefore_IsHonouredWithTheClock()
    {
        var transport = await ProvisionedAsync().ConfigureAwait(true);
        var immediateHandled = Signal();
        await using var subscription = transport.Subscribe(Spec(), (message, _) =>
        {
            _received.Enqueue((message.Id, message.DeliveryCount));
            if (message.Id == "now")
            {
                immediateHandled.SetResult();
            }

            return ValueTask.FromResult(Settlement.Ack);
        });

        await PublishAsync(transport, Message("later", notBefore: _clock.Now.AddMinutes(5)), Message("now")).ConfigureAwait(true);
        await immediateHandled.Task.WaitAsync(s_guard, Ct).ConfigureAwait(true);
        var beforeDue = _received.Select(entry => entry.Id).ToList();
        var idleBeforeDue = transport.WaitForIdleAsync(Ct).IsCompleted;
        _clock.Advance(TimeSpan.FromMinutes(5));
        await transport.WaitForIdleAsync(Ct).ConfigureAwait(true);

        beforeDue.Should().Equal("now");
        idleBeforeDue.Should().BeFalse();
        _received.Select(entry => entry.Id).Should().Equal("now", "later");
    }

    [Fact]
    public async Task DeduplicationId_SuppressesTheSecond()
    {
        var transport = await ProvisionedAsync().ConfigureAwait(true);
        await using var subscription = transport.Subscribe(Spec(), Record(_ => Settlement.Ack));

        await PublishAsync(transport, Message("first", deduplicationId: "d-1"), Message("second", deduplicationId: "d-1"), Message("third"))
            .ConfigureAwait(true);
        await transport.WaitForIdleAsync(Ct).ConfigureAwait(true);

        _received.Select(entry => entry.Id).Should().Equal("first", "third");
    }

    [Fact]
    public async Task Concurrency_NeverExceedsTheSubscriptionsMaxConcurrency()
    {
        var transport = await ProvisionedAsync().ConfigureAwait(true);
        var release = Signal();
        var started = 0;
        var running = 0;
        var mostAtOnce = 0;
        await using var subscription = transport.Subscribe(Spec(maxConcurrency: 2), async (message, _) =>
        {
            _received.Enqueue((message.Id, message.DeliveryCount));
            InterlockedMax(ref mostAtOnce, Interlocked.Increment(ref running));
            if (Interlocked.Increment(ref started) == 2)
            {
                release.SetResult();
            }

            await release.Task.WaitAsync(s_guard, CancellationToken.None).ConfigureAwait(false);
            Interlocked.Decrement(ref running);
            return Settlement.Ack;
        });

        await PublishAsync(transport, [.. Enumerable.Range(1, 6).Select(index => Message($"m{index}"))]).ConfigureAwait(true);
        await transport.WaitForIdleAsync(Ct).ConfigureAwait(true);

        _received.Should().HaveCount(6);
        mostAtOnce.Should().Be(2);
    }

    [Fact]
    public void Capabilities_AreOrderingDeduplicationNativeDelayLongDelayBatchingDeadLetter()
    {
        var transport = Transport();

        transport.Capabilities.Should().Be(TransportCapabilities.Ordering | TransportCapabilities.Deduplication | TransportCapabilities.NativeDelay
            | TransportCapabilities.LongDelay | TransportCapabilities.Batching | TransportCapabilities.DeadLetter);
    }

    [Fact]
    public async Task RetriedMessageOfAKey_KeepsItsPlace()
    {
        var transport = await ProvisionedAsync().ConfigureAwait(true);
        await using var subscription = transport.Subscribe(Spec(ordered: true),
            Record(message => message.Id == "k1" && message.DeliveryCount == 1 ? Settlement.Retry : Settlement.Ack));

        await PublishAsync(transport, Message("k1", key: "k"), Message("k2", key: "k")).ConfigureAwait(true);
        await transport.WaitForIdleAsync(Ct).ConfigureAwait(true);

        _received.Should().Equal(("k1", 1), ("k1", 2), ("k2", 1));
    }

    [Fact]
    public async Task DisposingTheSubscription_FinishesOrReturnsInFlightMessages()
    {
        var transport = await ProvisionedAsync().ConfigureAwait(true);
        var finish = Signal();
        var bothStarted = Signal();
        var started = 0;
        var first = transport.Subscribe(Spec(maxConcurrency: 2, ordered: true), async (message, ct) =>
        {
            _received.Enqueue((message.Id, message.DeliveryCount));
            if (Interlocked.Increment(ref started) == 2)
            {
                bothStarted.SetResult();
            }

            if (message.Id == "a1")
            {
                await finish.Task.WaitAsync(s_guard, CancellationToken.None).ConfigureAwait(false);
            }
            else
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, ct).ConfigureAwait(false);
            }

            return Settlement.Ack;
        });
        await PublishAsync(transport, Message("a1", key: "a"), Message("b1", key: "b"), Message("b2", key: "b")).ConfigureAwait(true);
        await bothStarted.Task.WaitAsync(s_guard, Ct).ConfigureAwait(true);

        var disposing = first.DisposeAsync().AsTask();
        finish.SetResult();
        await disposing.WaitAsync(s_guard, Ct).ConfigureAwait(true);
        var handledFirst = _received.ToList();
        _received.Clear();
        await using var second = transport.Subscribe(Spec(maxConcurrency: 2, ordered: true), Record(_ => Settlement.Ack));
        await transport.WaitForIdleAsync(Ct).ConfigureAwait(true);

        handledFirst.Should().BeEquivalentTo([("a1", 1), ("b1", 1)]);
        _received.Should().Equal(("b1", 1), ("b2", 1));
        transport.DeadLetters.Should().BeEmpty();
    }

    [Fact]
    public async Task DisposingTheSubscription_TakesNoNewMessage()
    {
        var transport = await ProvisionedAsync().ConfigureAwait(true);
        var subscription = transport.Subscribe(Spec(), Record(_ => Settlement.Ack));
        await subscription.DisposeAsync().ConfigureAwait(true);

        await PublishAsync(transport, Message("late")).ConfigureAwait(true);
        await transport.WaitForIdleAsync(Ct).ConfigureAwait(true);

        _received.Should().BeEmpty();
        transport.Published.Select(message => message.Id).Should().Equal("late");
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static void InterlockedMax(ref int target, int value)
    {
        var seen = Volatile.Read(ref target);
        while (value > seen)
        {
            var previous = Interlocked.CompareExchange(ref target, value, seen);
            if (previous == seen)
            {
                return;
            }

            seen = previous;
        }
    }

    private static SubscriptionSpec Spec(int maxConcurrency = 1, bool ordered = false) => new(Queue, [Topic], [Type], maxConcurrency, ordered);

    private static OutgoingMessage Message(string id, string? key = null, string? deduplicationId = null, DateTimeOffset? notBefore = null) =>
        new(id, Type, "{}"u8.ToArray()) { PartitionKey = key, DeduplicationId = deduplicationId, NotBefore = notBefore };

    private static async Task PublishAsync(InMemoryTransport transport, params OutgoingMessage[] messages)
    {
        foreach (var message in messages)
        {
            await transport.PublishAsync(message, Ct).ConfigureAwait(true);
        }
    }

    private InMemoryTransport Transport()
    {
        var options = new MessagingOptions { App = "conference", Service = "catalog" };
        return new InMemoryTransport(new IntegrationEventRegistry(), Options.Create(options), _clock.TimeProvider);
    }

    private async Task<InMemoryTransport> ProvisionedAsync()
    {
        var transport = Transport();
        await transport.EnsureTopologyAsync(TopologyMode.Provision, Ct).ConfigureAwait(true);
        return transport;
    }

    private MessageHandler Record(Func<IncomingMessage, Settlement> settle) => (message, _) =>
    {
        _received.Enqueue((message.Id, message.DeliveryCount));
        return ValueTask.FromResult(settle(message));
    };
}
