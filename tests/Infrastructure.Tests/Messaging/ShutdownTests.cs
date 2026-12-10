using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Infrastructure.Tests.Messaging.ConsumerFixtures;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using YAF.Application;
using YAF.Application.Messaging;
using YAF.Application.UnitOfWork;
using YAF.Core.Ids;
using YAF.Core.Messaging;
using YAF.Core.Results;
using YAF.Infrastructure.Health;
using YAF.Infrastructure.Messaging;
using YAF.Infrastructure.Messaging.Consuming;
using YAF.Infrastructure.Messaging.InMemory;
using YAF.Infrastructure.Messaging.Outbox;
using YAF.Infrastructure.Messaging.Transports;
using YAF.Testing;

namespace Infrastructure.Tests.Messaging;

// 06 §7 (graceful shutdown and back-pressure); plan 0027, T25. A host of the service conference.registrations on the in-memory transport, on
// the test's clock: the grace of 7 s passes only when the test advances it. Each door handler waits until the test opens the gate.
public sealed class ShutdownTests : IDisposable
{
    private static readonly TimeSpan s_grace = TimeSpan.FromSeconds(7);
    private static readonly TimeSpan s_guard = TimeSpan.FromSeconds(10);
    private static readonly TenantId s_tenant = TenantId.From(Guid.Parse("0193b2c4-0000-7000-8000-000000000001"));

    private readonly TestClock _clock = new(new DateTimeOffset(2026, 12, 10, 9, 0, 0, TimeSpan.Zero));
    private readonly DoorGate _gate = new();
    private readonly ClaimStore _store = new();
    private WatchedTime? _time;
    private IHost? _host;

    public void Dispose()
    {
        _gate.Open();
        _host?.Dispose();
    }

    [Fact]
    public async Task Stopping_FinishesAnInFlightHandlerWithinTheGrace()
    {
        var transport = await StartAsync().ConfigureAwait(true);
        await DeliverAsync(transport, "d1").ConfigureAwait(true);
        await _gate.UntilAsync(gate => gate.Entered.Count == 1, Ct).ConfigureAwait(true);

        var stopping = _host!.StopAsync(Ct);
        await Task.WhenAny(_gate.Cancelled, _time!.GraceStarted).WaitAsync(s_guard, Ct).ConfigureAwait(true);
        _gate.Open();
        await stopping.WaitAsync(s_guard, Ct).ConfigureAwait(true);

        _gate.Finished.Should().Equal("d1");
        (await ReturnedAsync(transport).ConfigureAwait(true)).Should().BeEmpty();
    }

    [Fact]
    public async Task Stopping_AfterTheGrace_ReturnsTheMessageForRedelivery()
    {
        var transport = await StartAsync().ConfigureAwait(true);
        await DeliverAsync(transport, "d1").ConfigureAwait(true);
        await _gate.UntilAsync(gate => gate.Entered.Count == 1, Ct).ConfigureAwait(true);

        var stopping = _host!.StopAsync(Ct);
        await _time!.GraceStarted.WaitAsync(s_guard, Ct).ConfigureAwait(true);
        _clock.Advance(s_grace);
        await stopping.WaitAsync(s_guard, Ct).ConfigureAwait(true);

        _gate.Finished.Should().BeEmpty();
        (await ReturnedAsync(transport).ConfigureAwait(true)).Should().Equal(("d1", 1));
    }

    // One handler at a time: d2 waits in the queue behind d1 when the host stops, and is handed back without running.
    [Fact]
    public async Task Stopping_TakesNoNewMessage()
    {
        var transport = await StartAsync(maxConcurrency: 1).ConfigureAwait(true);
        await DeliverAsync(transport, "d1").ConfigureAwait(true);
        await _gate.UntilAsync(gate => gate.Entered.Count == 1, Ct).ConfigureAwait(true);
        await DeliverAsync(transport, "d2").ConfigureAwait(true);

        var stopping = _host!.StopAsync(Ct);
        await _time!.GraceStarted.WaitAsync(s_guard, Ct).ConfigureAwait(true);
        _gate.Open();
        await stopping.WaitAsync(s_guard, Ct).ConfigureAwait(true);

        _gate.Entered.Should().Equal("d1");
        (await ReturnedAsync(transport).ConfigureAwait(true)).Should().Equal(("d2", 1));
    }

    [Fact]
    public async Task Stopping_TheRelayReleasesItsClaims()
    {
        await StartAsync(outbox: true).ConfigureAwait(true);
        await _store.Claimed.WaitAsync(s_guard, Ct).ConfigureAwait(true);

        await _host!.StopAsync(Ct).ConfigureAwait(true);

        _store.Released.Should().Equal(_store.Holders.Distinct());
        _store.Holders.Should().ContainSingle().Which.Should().StartWith("outbox-relay:");
    }

    [Fact]
    public async Task Concurrency_NeverExceedsMaxConcurrency()
    {
        var transport = await StartAsync(maxConcurrency: 2).ConfigureAwait(true);
        foreach (var door in new[] { "d1", "d2", "d3", "d4", "d5" })
        {
            await DeliverAsync(transport, door).ConfigureAwait(true);
        }

        await _gate.UntilAsync(gate => gate.Entered.Count == 2, Ct).ConfigureAwait(true);
        _gate.Open();
        await transport.WaitForIdleAsync(Ct).WaitAsync(s_guard, Ct).ConfigureAwait(true);

        _gate.Finished.Should().HaveCount(5);
        _gate.MostAtOnce.Should().Be(2);
    }

    // With room for two, k2 waits behind k1 of the same key and x of another key takes the second place; unordered, k2 would take it.
    [Fact]
    public async Task OrderedSubscription_HandlesOneMessagePerKeyAtATime()
    {
        var transport = await StartAsync(maxConcurrency: 2).ConfigureAwait(true);
        await DeliverAsync(transport, "k1", key: "k").ConfigureAwait(true);
        await _gate.UntilAsync(gate => gate.Entered.Count == 1, Ct).ConfigureAwait(true);
        await DeliverAsync(transport, "k2", key: "k").ConfigureAwait(true);
        await DeliverAsync(transport, "x", key: "other").ConfigureAwait(true);

        await _gate.UntilAsync(gate => gate.Entered.Count == 2, Ct).ConfigureAwait(true);
        var whileK1Ran = _gate.Entered;
        _gate.Open();
        await transport.WaitForIdleAsync(Ct).WaitAsync(s_guard, Ct).ConfigureAwait(true);

        whileK1Ran.Should().Equal("k1", "x");
        _gate.Finished.Where(door => door != "x").Should().Equal("k1", "k2");
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ValueTask DeliverAsync(InMemoryTransport transport, string door, string? key = null) =>
        transport.DeliverAsync(new DoorClosedV1(door), s_tenant, null, key, Ct);

    // What the stopped subscription handed back to its queue, with the delivery counts: a new subscription of the queue receives it.
    private static async Task<IReadOnlyList<(string Door, int DeliveryCount)>> ReturnedAsync(InMemoryTransport transport)
    {
        var returned = new List<(string, int)>();
        var spec = new SubscriptionSpec("conference.registrations", ["conference.catalog.events"], ["conference.catalog.door-closed.v1"], 1, ordered: true);
        await using (transport.Subscribe(spec, (message, _) =>
        {
            lock (returned)
            {
                returned.Add((JsonDocument.Parse(message.Body).RootElement.GetProperty("data").GetProperty("door").GetString()!,
                    message.DeliveryCount));
            }

            return ValueTask.FromResult(Settlement.Ack);
        }).ConfigureAwait(true))
        {
            await transport.WaitForIdleAsync(Ct).WaitAsync(s_guard, Ct).ConfigureAwait(true);
        }

        lock (returned)
        {
            return [.. returned];
        }
    }

    // The host, with the door handler of this file and, with outbox, the relay over the claim store.
    private async Task<InMemoryTransport> StartAsync(int maxConcurrency = 8, bool outbox = false)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Production });
        builder.Configuration.AddInMemoryCollection([
            KeyValuePair.Create("Messaging:App", (string?)"conference"),
            KeyValuePair.Create("Messaging:Service", (string?)"registrations"),
            KeyValuePair.Create("Messaging:Transport", (string?)InMemoryTransport.Key),
            KeyValuePair.Create("Messaging:Topology", (string?)"Provision"),
            KeyValuePair.Create("Messaging:ShutdownGrace", (string?)s_grace.ToString()),
            KeyValuePair.Create("Messaging:MaxConcurrency", (string?)maxConcurrency.ToString(CultureInfo.InvariantCulture)),
        ]);
        builder.Logging.AddFakeLogging();
        _time = new WatchedTime(_clock.TimeProvider);
        builder.Services.AddSingleton<TimeProvider>(_time);
        builder.Services.AddYafApplication(_ => { });
        builder.Services.AddSingleton(_gate).AddSingleton<FakeUnitOfWork>()
            .AddSingleton(provider => new InMemoryInboxStore(provider.GetRequiredService<FakeUnitOfWork>()))
            .AddScoped<IUnitOfWork>(provider => provider.GetRequiredService<InMemoryInboxStore>())
            .AddSingleton<IInboxStore>(provider => provider.GetRequiredService<InMemoryInboxStore>())
            .AddScoped(provider => provider.GetRequiredService<InMemoryInboxStore>().DeadLettersOf(provider))
            .AddScoped(provider => new HoldDoor(provider.GetRequiredService<DoorGate>()));
        if (outbox)
        {
            builder.Services.AddScoped<IOutboxStore>(_ => _store).AddSingleton(new HeartbeatRegistry(_time))
                .AddSingleton<IHeartbeatRegistry>(provider => provider.GetRequiredService<HeartbeatRegistry>());
        }

        builder.AddYafMessaging(messaging => messaging.AddHandlersFrom<ConsumerHost>().UseTransportFromConfiguration());
        _host = builder.Build();
        await _host.StartAsync(Ct).ConfigureAwait(false);
        return (InMemoryTransport)_host.Services.GetRequiredKeyedService<IMessageTransport>(InMemoryTransport.Key);
    }

    // The test's clock, which tells when a timer of the grace is set: the consumer has begun to stop.
    private sealed class WatchedTime(TimeProvider inner) : TimeProvider
    {
        private readonly TaskCompletionSource _graceStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task GraceStarted => _graceStarted.Task;

        public override TimeZoneInfo LocalTimeZone => inner.LocalTimeZone;

        public override long TimestampFrequency => inner.TimestampFrequency;

        public override DateTimeOffset GetUtcNow() => inner.GetUtcNow();

        public override long GetTimestamp() => inner.GetTimestamp();

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = inner.CreateTimer(callback, state, dueTime, period);
            if (dueTime == s_grace)
            {
                _graceStarted.TrySetResult();
            }

            return timer;
        }
    }

    // Claims nothing, and records the holders that claimed and released.
    private sealed class ClaimStore : IOutboxStore
    {
        private readonly List<string> _holders = [];
        private readonly List<string> _released = [];
        private readonly TaskCompletionSource _claimed = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Claimed => _claimed.Task;

        public IReadOnlyList<string> Holders
        {
            get
            {
                lock (_holders)
                {
                    return [.. _holders];
                }
            }
        }

        public IReadOnlyList<string> Released
        {
            get
            {
                lock (_holders)
                {
                    return [.. _released];
                }
            }
        }

        public void Add(OutboxMessage message) => throw new NotSupportedException();

        public ValueTask<IReadOnlyList<OutboxMessage>> ClaimAsync(OutboxClaim claim, CancellationToken ct)
        {
            lock (_holders)
            {
                _holders.Add(claim.Holder);
            }

            _claimed.TrySetResult();
            return ValueTask.FromResult<IReadOnlyList<OutboxMessage>>([]);
        }

        public ValueTask MarkPublishedAsync(MessageId id, CancellationToken ct) => throw new NotSupportedException();

        public ValueTask RecordFailureAsync(MessageId id, int attempts, DateTimeOffset notBefore, string lastError, bool park, CancellationToken ct) =>
            throw new NotSupportedException();

        public ValueTask ReleaseClaimsAsync(string holder, CancellationToken ct)
        {
            lock (_holders)
            {
                _released.Add(holder);
            }

            return ValueTask.CompletedTask;
        }

        public ValueTask<OutboxBacklog> MeasureAsync(CancellationToken ct) => ValueTask.FromResult(new OutboxBacklog(0, 0, null));
    }
}

[IntegrationEvent("conference.catalog.door-closed", 1)]
internal sealed record DoorClosedV1(string Door) : IIntegrationEvent;

[JsonSerializable(typeof(DoorClosedV1))]
internal sealed partial class DoorEventsContext : JsonSerializerContext;

// What the door handlers do: which doors entered and finished, in order, and the most that ran at once. They wait until Open.
internal sealed class DoorGate
{
    private readonly Lock _lock = new();
    private readonly List<string> _entered = [];
    private readonly List<string> _finished = [];
    private readonly List<(Func<DoorGate, bool> Done, TaskCompletionSource Reached)> _waiters = [];
    private readonly TaskCompletionSource _open = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _cancelled = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _running;
    private int _mostAtOnce;

    public Task Cancelled => _cancelled.Task;

    public IReadOnlyList<string> Entered
    {
        get
        {
            lock (_lock)
            {
                return [.. _entered];
            }
        }
    }

    public IReadOnlyList<string> Finished
    {
        get
        {
            lock (_lock)
            {
                return [.. _finished];
            }
        }
    }

    public int MostAtOnce
    {
        get
        {
            lock (_lock)
            {
                return _mostAtOnce;
            }
        }
    }

    public void Open() => _open.TrySetResult();

    public async Task PassAsync(string door, CancellationToken ct)
    {
        lock (_lock)
        {
            _entered.Add(door);
            _mostAtOnce = Math.Max(_mostAtOnce, ++_running);
            Changed();
        }

        try
        {
            await _open.Task.WaitAsync(ct).ConfigureAwait(false);
            lock (_lock)
            {
                _finished.Add(door);
            }
        }
        catch (OperationCanceledException)
        {
            _cancelled.TrySetResult();
            throw;
        }
        finally
        {
            lock (_lock)
            {
                _running--;
            }
        }
    }

    // Completes once the condition holds; it is checked now and each time a door enters.
    public Task UntilAsync(Func<DoorGate, bool> condition, CancellationToken ct)
    {
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_lock)
        {
            _waiters.Add((condition, reached));
            Changed();
        }

        return reached.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
    }

    private void Changed()
    {
        foreach (var waiter in _waiters.Where(waiter => waiter.Done(this)).ToList())
        {
            _waiters.Remove(waiter);
            waiter.Reached.SetResult();
        }
    }
}

[Consumer("tests.door-hold")]
internal sealed class HoldDoor(DoorGate gate) : IIntegrationEventHandler<DoorClosedV1>
{
    public async ValueTask<Result> HandleAsync(DoorClosedV1 e, MessageContext context, CancellationToken ct)
    {
        await gate.PassAsync(e.Door, ct).ConfigureAwait(false);
        return Result.Success();
    }
}
