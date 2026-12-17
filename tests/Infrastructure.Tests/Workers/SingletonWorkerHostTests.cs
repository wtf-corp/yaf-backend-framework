using Infrastructure.Tests.Messaging.ConsumerFixtures;
using Infrastructure.Tests.Workers.Fixtures;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using YAF.Application.Telemetry;
using YAF.Infrastructure.Health;
using YAF.Infrastructure.Workers;

namespace Infrastructure.Tests.Workers;

// 07 §4, §5 items 4 and 5; plan 0032, T36. Time is the test's clock: a tick moves it and then waits until every loop waits on it again.
public sealed class SingletonWorkerHostTests : IDisposable
{
    private const string Name = "tests.sweeper";
    private static readonly TimeSpan s_tick = TimeSpan.FromSeconds(5);

    private readonly CountingClock _clock = new();
    private readonly InMemoryDistributedLock _lock = new();
    private readonly List<IHost> _hosts = [];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _hosts.ForEach(host => host.Dispose());

    [Fact]
    public async Task OfThreeHosts_OneRunsTheLoop()
    {
        Probe holder = new(), second = new(), third = new();
        await StartAsync(holder);
        await StartAsync(second);
        await StartAsync(third);

        await TickAsync(4, loops: 3);

        (holder.Runs, second.Runs, third.Runs).Should().Be((3, 0, 0), "the holder runs at 0, 10 and 20 s");
        _lock.Attempts.Should().Be(11, "the holder asked once, and each of the others at the start and on each tick");
    }

    [Fact]
    public async Task AnotherTakesOver_WhenTheHolderStops()
    {
        Probe holder = new() { Work = UntilCancelledAsync }, other = new();
        var first = await StartAsync(holder);
        await StartAsync(other);
        await TickAsync(1, loops: 2);
        var runsBesideTheHolder = other.Runs;

        await first.StopAsync(Ct);
        await TickUntilAsync(() => other.Runs == 1);

        runsBesideTheHolder.Should().Be(0);
        (holder.Runs, holder.LastToken.IsCancellationRequested).Should().Be((1, true));
    }

    // The handle is disposed all the same, and the lock acquired again for the next run.
    [Fact]
    public async Task LostLock_CancelsTheLoop()
    {
        var probe = new Probe { Work = UntilCancelledAsync };
        var host = await StartAsync(probe);
        var cancelled = probe.LastToken;

        await _lock.LoseAsync(Name);
        await TickUntilAsync(() => probe.Runs == 2);

        cancelled.IsCancellationRequested.Should().BeTrue();
        (_lock.Attempts, _lock.Disposals, probe.LastToken.IsCancellationRequested).Should().Be((2, 1, false));
        Logs(host).Should().NotContain(record => record.Id.Id == TelemetryCatalog.SingletonWorkerFailed);
    }

    // The owner's decision of 2026-12-17 on #1744: a lost lock is logged by the worker's name, with no value.
    [Fact]
    public async Task LostLock_IsLoggedAs5024()
    {
        var probe = new Probe { Work = UntilCancelledAsync };
        var host = await StartAsync(probe);

        await _lock.LoseAsync(Name);
        await TickUntilAsync(() => probe.Runs == 2);

        var record = Logs(host).Should().ContainSingle(record => record.Id.Id == TelemetryCatalog.SingletonWorkerLockLost).Subject;
        (record.Id.Name, record.Level, record.GetStructuredStateValue("WorkerName"))
            .Should().Be((nameof(TelemetryCatalog.SingletonWorkerLockLost), LogLevel.Warning, Name));
        record.StructuredState!.Select(pair => pair.Key).Should().BeEquivalentTo("WorkerName", "{OriginalFormat}");
    }

    // Only Lost is a lost lock.
    [Fact]
    public async Task HostStopping_LogsNoLostLock()
    {
        var probe = new Probe { Work = UntilCancelledAsync };
        var host = await StartAsync(probe);

        await host.StopAsync(Ct);

        probe.LastToken.IsCancellationRequested.Should().BeTrue();
        Logs(host).Should().NotContain(record => record.Id.Id == TelemetryCatalog.SingletonWorkerLockLost);
    }

    [Fact]
    public async Task HostWithoutALock_FailsTheStartNamingTheFix()
    {
        var start = () => StartAsync(new Probe(), withLock: false);

        (await start.Should().ThrowAsync<OptionsValidationException>())
            .Which.Message.Should().Contain(nameof(IDistributedLock)).And.Contain("AddYafLeaseLock");
    }

    // Four ticks are more than the three intervals after which a heartbeat is stalled.
    [Fact]
    public async Task Host_BeatsWhileItWaitsAndWhileItRuns()
    {
        var work = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var probe = new Probe { Interval = TimeSpan.FromHours(1), Work = _ => work.Task };
        var held = await _lock.TryAcquireAsync(Name, Ct);
        var heartbeats = (await StartAsync(probe)).Services.GetRequiredService<HeartbeatRegistry>();

        await TickAsync(4);
        var whileAnotherHolds = (probe.Runs, heartbeats.AnyStalled());
        await held!.DisposeAsync();
        await TickAsync(5);
        var whileItRuns = (probe.Runs, heartbeats.AnyStalled());
        work.SetResult();
        await TickAsync(5);
        var whileItPauses = (probe.Runs, heartbeats.AnyStalled());

        (whileAnotherHolds, whileItRuns, whileItPauses).Should().Be(((0, false), (1, false), (1, false)));
        heartbeats.Invoking(registry => registry.Register($"yaf.singleton.{Name}", s_tick)).Should().Throw<InvalidOperationException>();
    }

    // Another instance may run the worker by then, so a run that does not stop is a stuck loop (07 §5 item 5).
    [Fact]
    public async Task RunThatGoesOnAfterTheLockIsLost_StallsTheHeartbeat()
    {
        var work = new TaskCompletionSource();
        var host = await StartAsync(new Probe { Work = _ => work.Task });

        await _lock.LoseAsync(Name);
        _clock.Advance(s_tick * 3);

        host.Services.GetRequiredService<HeartbeatRegistry>().AnyStalled().Should().BeTrue();
        work.SetResult();
    }

    [Fact]
    public async Task ThrowingWorker_IsLoggedByTypeAndTriedAgain()
    {
        var probe = new Probe { Work = _ => throw new InvalidOperationException("attendee-0001@example.test") };
        var host = await StartAsync(probe);
        probe.Work = _ => Task.CompletedTask;

        await TickUntilAsync(() => probe.Runs == 2);

        _lock.Disposals.Should().Be(1, "the failed run released the lock");
        ShouldHaveLoggedOneFailure(host);
    }

    [Fact]
    public async Task LockThatCannotBeAsked_IsLoggedByTypeAndAskedAgain()
    {
        var probe = new Probe();
        _lock.FailNextAttempt(new InvalidOperationException("attendee-0001@example.test"));
        var host = await StartAsync(probe);

        await TickUntilAsync(() => probe.Runs == 1);

        ShouldHaveLoggedOneFailure(host);
    }

    [Fact]
    public async Task MigratorHost_RunsNoWorker()
    {
        var probe = new Probe();

        var host = await StartAsync(probe, migrator: true);
        await host.Services.GetServices<IHostedService>().OfType<BackgroundService>().Single().ExecuteTask!.WaitAsync(s_tick, Ct);

        (probe.Runs, _lock.Attempts).Should().Be((0, 0));
    }

    private static Task UntilCancelledAsync(CancellationToken ct) => Task.Delay(Timeout.Infinite, ct);

    private static IReadOnlyList<FakeLogRecord> Logs(IHost host) => host.Services.GetFakeLogCollector().GetSnapshot();

    // The message of an exception may hold personal data (12 §2 rule 3), so only its type is logged.
    private static void ShouldHaveLoggedOneFailure(IHost host)
    {
        var record = Logs(host).Should().ContainSingle(record => record.Id.Id == TelemetryCatalog.SingletonWorkerFailed).Subject;
        (record.Level, record.GetStructuredStateValue("WorkerName"), record.GetStructuredStateValue("ExceptionType"))
            .Should().Be((LogLevel.Error, Name, typeof(InvalidOperationException).ToString()));
        Logs(host).Should().NotContain(r => r.Message.Contains("attendee-0001", StringComparison.Ordinal) || r.Exception != null);
    }

    private async Task TickAsync(int ticks, int loops = 1)
    {
        for (var tick = 0; tick < ticks; tick++)
        {
            var set = _clock.TimersSet;
            _clock.Advance(s_tick);
            await _clock.UntilSetAsync(set + loops, Ct).ConfigureAwait(false);
        }
    }

    private async Task TickUntilAsync(Func<bool> condition)
    {
        for (var tick = 0; tick < 20 && !condition(); tick++)
        {
            await TickAsync(1).ConfigureAwait(false);
        }

        condition().Should().BeTrue();
    }

    // One instance, with the lock all instances share; returns once its loop waits. AddYafSingletonWorker keeps the probe registered before it.
    private async Task<IHost> StartAsync(Probe probe, bool withLock = true, bool migrator = false)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Logging.AddFakeLogging();
        builder.Services.AddSingleton<TimeProvider>(_clock).AddSingleton<ISingletonWorker>(probe).AddSingleton<HeartbeatRegistry>()
            .AddSingleton<IHeartbeatRegistry>(provider => provider.GetRequiredService<HeartbeatRegistry>())
            .AddYafSingletonWorker<Probe>().AddYafSingletonWorker<Probe>();
        if (withLock)
        {
            builder.Services.AddSingleton<IDistributedLock>(_lock);
        }

        if (migrator)
        {
            builder.Services.Add(ServiceDescriptor.Singleton(typeof(IHostedService), MigratorWorker.StandIn()));
        }

        var host = builder.Build();
        _hosts.Add(host);
        var set = _clock.TimersSet;
        await host.StartAsync(Ct).ConfigureAwait(false);
        await _clock.UntilSetAsync(migrator ? set : set + 1, Ct).ConfigureAwait(false);
        return host;
    }

    private sealed class Probe : ISingletonWorker
    {
        private int _runs;

        public string Name => SingletonWorkerHostTests.Name;

        public TimeSpan Interval { get; init; } = s_tick * 2;

        public Func<CancellationToken, Task> Work { get; set; } = _ => Task.CompletedTask;

        public int Runs => Volatile.Read(ref _runs);

        public CancellationToken LastToken { get; private set; }

        public ValueTask RunAsync(CancellationToken ct)
        {
            LastToken = ct;
            Interlocked.Increment(ref _runs);
            return new(Work(ct));
        }
    }

    // A waiting loop has one timer of at most a tick, so each tick makes it set another.
    private sealed class CountingClock : FakeTimeProvider
    {
        private int _timersSet;

        public int TimersSet => Volatile.Read(ref _timersSet);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = base.CreateTimer(callback, state, dueTime, period);
            Interlocked.Increment(ref _timersSet);
            return timer;
        }

        public async Task UntilSetAsync(int timers, CancellationToken ct)
        {
            var started = System.GetTimestamp();
            while (TimersSet < timers)
            {
                System.GetElapsedTime(started).Should().BeLessThan(TimeSpan.FromSeconds(10), "the loops wait on the clock again");
                ct.ThrowIfCancellationRequested();
                await Task.Yield();
            }
        }
    }
}
