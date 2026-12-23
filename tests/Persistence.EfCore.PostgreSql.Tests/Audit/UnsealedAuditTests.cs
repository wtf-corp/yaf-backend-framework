using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using Persistence.EfCore.PostgreSql.Tests.Tenancy;
using YAF.Application;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Application.Security;
using YAF.Application.Telemetry;
using YAF.Core.Ids;
using YAF.Infrastructure.Health;
using YAF.Infrastructure.Workers;
using YAF.Persistence.EfCore.Audit;
using YAF.Persistence.EfCore.PostgreSql;
using YAF.Testing;
using YAF.Testing.Integration;
using static Persistence.EfCore.PostgreSql.Tests.Protection.RepositoryProtectionTests;

namespace Persistence.EfCore.PostgreSql.Tests.Audit;

// Rows committed and not yet sealed are reported (05 §7, Unsealed window; 12 §5, §6, §9 item 2; 09 §8; plan 0023, T45): the gauges
// yaf.audit.unsealed and yaf.audit.seal.lag, readiness degraded and audit.seal_lag recorded once while the oldest is past the threshold, and
// the heartbeat of the worker host that runs the sealer; only the holder of the sealer's lock measures (07 §4, amendment of 2026-12-17; plan
// 0033, T28). A snapshot's xmin is held back by a transaction open anywhere on the server, so the class has a container of its own; writer
// and sealer share one test clock, so a row's age is the clock's.
[Trait("Category", "Docker")]
public sealed class UnsealedAuditTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private const string AuditCheck = "yaf.audit.CourseContext";

    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = TenantId.New();
    private readonly KeyValuePair<string, string?>[] _keys = Instance<CourseContext>.NewRingKeys();
    private readonly StepClock _clock = new();

    [Fact]
    public async Task Unsealed_RisesWhileStoppedAndReturnsToZeroAfterSeal()
    {
        var connection = await NewDatabaseAsync();
        using var writer = Writer(connection);
        using var sealer = Sealer(connection);
        using var unsealed = Collector<long>(sealer, TelemetryCatalog.AuditUnsealedMetric);
        await SaveAndMeasureAsync(writer, sealer, unsealed, "First");
        await SaveAndMeasureAsync(writer, sealer, unsealed, "Second");

        await SealAsync(sealer);
        await MeasureAsync(sealer, unsealed);

        unsealed.GetMeasurementSnapshot().Select(measurement => measurement.Value).Should().Equal(1L, 2L, 0L);
    }

    [Fact]
    public async Task OldestPastThreshold_DegradesReadinessAndRecordsSealLagOnce()
    {
        var connection = await NewDatabaseAsync();
        using var writer = Writer(connection);
        using var sealer = Sealer(connection);
        await SaveCourseAsync(writer, "Late");
        _clock.Advance(TimeSpan.FromSeconds(61));

        await MeasureAsync(sealer);
        await MeasureAsync(sealer);

        var entry = await AuditHealthAsync(sealer);
        (entry.Status, entry.Description, entry.Exception, entry.Data.Count).Should().Be((HealthStatus.Degraded, null, null, 0));
        entry.Tags.Should().Equal(YafHealthTags.Ready);
        sealer.Events.Where(e => e.Type == SecurityEventTypes.AuditSealLag).Should().ContainSingle()
            .Which.Severity.Should().Be(SecurityEventSeverity.Warning);
    }

    [Fact]
    public async Task SealLag_IsTheOldestRowsAgeInSeconds()
    {
        var connection = await NewDatabaseAsync();
        using var writer = Writer(connection);
        using var sealer = Sealer(connection);
        using var lag = Collector<double>(sealer, TelemetryCatalog.AuditSealLagMetric);
        await SaveCourseAsync(writer, "Oldest");
        _clock.Advance(TimeSpan.FromSeconds(10));
        await SaveCourseAsync(writer, "Newer");
        _clock.Advance(TimeSpan.FromSeconds(20));

        await MeasureAsync(sealer, lag);

        lag.LastMeasurement!.Value.Should().Be(30d);
    }

    [Fact]
    public async Task UnderThreshold_IsHealthy()
    {
        var connection = await NewDatabaseAsync();
        using var writer = Writer(connection);
        using var sealer = Sealer(connection);
        await SaveCourseAsync(writer, "Recent");
        _clock.Advance(TimeSpan.FromSeconds(59));

        await MeasureAsync(sealer);

        var entry = await AuditHealthAsync(sealer);
        (entry.Status, entry.Description, entry.Exception, entry.Data.Count).Should().Be((HealthStatus.Healthy, null, null, 0));
        sealer.Events.Should().NotContain(e => e.Type == SecurityEventTypes.AuditSealLag);
    }

    [Fact]
    public async Task Holder_BeatsTheHeartbeatOfTheWorkerHost()
    {
        var connection = await NewDatabaseAsync();
        using var writer = Writer(connection);
        using var services = ServiceHost(connection);
        var host = WorkerHost(services);
        await SaveCourseAsync(writer, "Before the start");
        await host.StartAsync(_ct);
        await Eventually.Async(async () => (await SealsAsync(writer).ConfigureAwait(true)).Should().Be(1), TimeSpan.FromSeconds(30), _ct);

        // Three intervals without a beat stall the heartbeat; the worker host beats it while the run seals the row written meanwhile.
        await SaveCourseAsync(writer, "After the start");
        await _clock.StepAsync(TimeSpan.FromSeconds(15), _ct);
        await Eventually.Async(async () => (await SealsAsync(writer).ConfigureAwait(true)).Should().Be(2), TimeSpan.FromSeconds(30), _ct);
        var live = await services.GetRequiredService<HealthCheckService>()
            .CheckHealthAsync(registration => registration.Tags.Contains(YafHealthTags.Live), _ct);
        await host.StopAsync(_ct);

        live.Status.Should().Be(HealthStatus.Healthy);
        var registry = services.GetRequiredService<IHeartbeatRegistry>();
        registry.Invoking(r => r.Register("yaf.singleton.yaf.audit-sealer", TimeSpan.FromSeconds(5))).Should().Throw<InvalidOperationException>();
        registry.Invoking(r => r.Register("yaf.audit-sealer", TimeSpan.FromSeconds(5))).Should().NotThrow();
    }

    [Fact]
    public async Task Holder_RunLongerThanThreeIntervals_StaysLive()
    {
        var connection = await NewDatabaseAsync();
        using var writer = Writer(connection);
        var liveness = new ConcurrentQueue<HealthStatus>();
        using var services = ServiceHost(connection, builder => SlowBatches.Register(builder, _clock, liveness));
        var host = WorkerHost(services);
        await SaveCoursesAsync(writer, 500);

        await host.StartAsync(_ct);
        await Eventually.Async(
            () =>
            {
                liveness.Should().HaveCount(2);
                return Task.CompletedTask;
            },
            TimeSpan.FromSeconds(30),
            _ct);
        await host.StopAsync(_ct);

        liveness.Should().Equal(HealthStatus.Healthy, HealthStatus.Healthy);
    }

    // Only the holder measures the unsealed rows (07 §4, amendment of 2026-12-17): an instance that is refused the lock reports no backlog.
    [Fact]
    public async Task NotTheHolder_ReportsNoBacklog()
    {
        var connection = await NewDatabaseAsync();
        using var writer = Writer(connection);
        var refusing = new RefusingLock();
        using var services = ServiceHost(connection, builder =>
        {
            builder.AddSingleton<IDistributedLock>(refusing);
            builder.AddScoped<IAuditSealer>(_ => new SealsNothing());
        });
        var host = WorkerHost(services);
        await SaveCourseAsync(writer, "Late");
        _clock.Advance(TimeSpan.FromSeconds(61));

        // A second refusal comes after the worker host's pause of five seconds, well after a wrongly started run would have measured.
        await host.StartAsync(_ct);
        await Eventually.Async(
            () =>
            {
                _clock.Advance(TimeSpan.FromSeconds(5));
                refusing.Attempts.Should().BeGreaterThanOrEqualTo(2);
                return Task.CompletedTask;
            },
            TimeSpan.FromSeconds(30),
            _ct);
        var entry = await AuditHealthAsync(services);
        await host.StopAsync(_ct);

        entry.Status.Should().Be(HealthStatus.Healthy);
    }

    // A holder that loses the lock stops reporting the backlog it last measured, since the new holder reports it. Its sealer seals nothing,
    // so that it measures a backlog.
    [Fact]
    public async Task HolderThatLosesTheLock_ReportsNoBacklogAnyMore()
    {
        var connection = await NewDatabaseAsync();
        using var writer = Writer(connection);
        using var lost = new CancellationTokenSource();
        using var services = ServiceHost(connection, builder =>
        {
            builder.AddSingleton<IDistributedLock>(new GrantingLock(lost.Token));
            builder.AddScoped<IAuditSealer>(_ => new SealsNothing());
        });
        var host = WorkerHost(services);
        await SaveCourseAsync(writer, "Late");
        _clock.Advance(TimeSpan.FromSeconds(61));
        await host.StartAsync(_ct);
        await Eventually.Async(
            async () => (await AuditHealthAsync(services).ConfigureAwait(true)).Status.Should().Be(HealthStatus.Degraded), TimeSpan.FromSeconds(30), _ct);

        await lost.CancelAsync();

        await Eventually.Async(
            async () => (await AuditHealthAsync(services).ConfigureAwait(true)).Status.Should().Be(HealthStatus.Healthy), TimeSpan.FromSeconds(30), _ct);
        await host.StopAsync(_ct);
    }

    // The host of the singleton workers, internal to YAF.Infrastructure; it runs the sealer while it holds the lock yaf.audit-sealer.
    private static BackgroundService WorkerHost(IServiceProvider services)
        => services.GetServices<IHostedService>().OfType<BackgroundService>().Single(hosted => hosted.GetType().Name == "SingletonWorkerHost");

    private async Task<HealthReportEntry> AuditHealthAsync(IServiceProvider services)
    {
        var report = await services.GetRequiredService<HealthCheckService>()
            .CheckHealthAsync(registration => registration.Name == AuditCheck, _ct).ConfigureAwait(true);
        return report.Entries[AuditCheck];
    }

    private async Task<string> NewDatabaseAsync() => (await IsolationHost.CreateAsync(postgres, _ct).ConfigureAwait(true)).ConnectionString;

    private Instance<CourseContext> Writer(string connection) => new(connection, _tenant, _keys, _clock);

    // A host whose scopes act as the system principal, as the sealer's do; it keeps the security events recorded in it.
    private Instance<CourseContext> Sealer(string connection) => new(
        connection,
        _tenant,
        _keys,
        _clock,
        services => services.AddSingleton<IExecutionContextAccessor>(FakeExecutionContext.ForSystem("audit-sealer", _tenant)));

    // The services of AddYafPostgres and AddYafApplication for the course context, as a service registers them; scopes are validated.
    private ServiceProvider ServiceHost(string connection, Action<IServiceCollection>? configure = null)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
        builder.Configuration.AddInMemoryCollection([KeyValuePair.Create<string, string?>("ConnectionStrings:courses", connection)]);
        builder.Configuration.AddInMemoryCollection(_keys);
        builder.Services.AddSingleton<TimeProvider>(_clock);
        builder.Services.AddYafApplication(_ => { });
        builder.AddYafPostgres<CourseContext>("courses");
        configure?.Invoke(builder.Services);
        return builder.Services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    }

    private static MetricCollector<T> Collector<T>(Instance<CourseContext> sealer, string instrument)
        where T : struct
    {
        using var scope = sealer.CreateScope();
        return new MetricCollector<T>(scope.ServiceProvider.GetRequiredService<IMeterFactory>(), TelemetryCatalog.PersistenceEfCoreSource, instrument);
    }

    private async Task SaveCourseAsync(Instance<CourseContext> writer, string title)
    {
        var course = new CourseData();
        Course.Create(CourseId.New(), title).Snapshot(course);
        await writer.SaveAsync(
            (db, _) =>
            {
                db.Courses.Add(course);
                return Task.CompletedTask;
            },
            _ct).ConfigureAwait(true);
    }

    private async Task SaveCoursesAsync(Instance<CourseContext> writer, int count)
    {
        var courses = Enumerable.Range(0, count).Select(i =>
        {
            var course = new CourseData();
            Course.Create(CourseId.New(), $"Course {i}").Snapshot(course);
            return course;
        }).ToList();
        await writer.SaveAsync(
            (db, _) =>
            {
                db.Courses.AddRange(courses);
                return Task.CompletedTask;
            },
            _ct).ConfigureAwait(true);
    }

    private async Task SaveAndMeasureAsync<T>(Instance<CourseContext> writer, Instance<CourseContext> sealer, MetricCollector<T> collector, string title)
        where T : struct
    {
        await SaveCourseAsync(writer, title).ConfigureAwait(true);
        await MeasureAsync(sealer, collector).ConfigureAwait(true);
    }

    // Measures once in a scope of the sealer host, inside a cross-tenant elevation, as the service does after each run, then reads the gauge.
    private async Task MeasureAsync<T>(Instance<CourseContext> sealer, MetricCollector<T> collector)
        where T : struct
    {
        await MeasureAsync(sealer).ConfigureAwait(true);
        collector.RecordObservableInstruments();
    }

    private async Task MeasureAsync(Instance<CourseContext> sealer)
    {
        using var scope = sealer.CreateScope();
        var services = scope.ServiceProvider;
        var elevation = await services.GetRequiredService<ITenantElevation>().CrossTenantAsync("audit-sealer", _ct).ConfigureAwait(true);
        await using (elevation.ConfigureAwait(true))
        {
            await services.GetRequiredService<UnsealedAuditMonitor>()
                .MeasureAsync(services.GetRequiredService<CourseContext>(), services.GetRequiredService<ISecurityEventRecorder>(), _ct)
                .ConfigureAwait(true);
        }
    }

    private Task<int> SealsAsync(Instance<CourseContext> writer) => writer.ReadAsync((db, _) => db.AuditSeals.CountAsync(_ct));

    private async Task SealAsync(Instance<CourseContext> sealer)
    {
        using var scope = sealer.CreateScope();
        var elevation = await scope.ServiceProvider.GetRequiredService<ITenantElevation>().CrossTenantAsync("audit-sealer", _ct).ConfigureAwait(true);
        await using (elevation.ConfigureAwait(true))
        {
            await scope.ServiceProvider.GetRequiredService<IAuditSealer>().SealAsync(_ct).ConfigureAwait(true);
        }
    }

    private async Task<HealthReportEntry> AuditHealthAsync(Instance<CourseContext> sealer)
    {
        using var scope = sealer.CreateScope();
        var report = await scope.ServiceProvider.GetRequiredService<HealthCheckService>()
            .CheckHealthAsync(registration => registration.Name == AuditCheck, _ct).ConfigureAwait(true);
        return report.Entries[AuditCheck];
    }

    // A lock that another instance holds: it refuses every attempt and counts them.
    private sealed class RefusingLock : IDistributedLock
    {
        private int _attempts;

        public int Attempts => Volatile.Read(ref _attempts);

        public ValueTask<IDistributedLockHandle?> TryAcquireAsync(string name, CancellationToken ct)
        {
            Interlocked.Increment(ref _attempts);
            return ValueTask.FromResult<IDistributedLockHandle?>(null);
        }
    }

    private sealed class SealsNothing : IAuditSealer
    {
        public Task<int> SealAsync(CancellationToken ct) => Task.FromResult(0);
    }

    // A lock that is given at once and lost when the test cancels the token.
    private sealed class GrantingLock(CancellationToken lost) : IDistributedLock, IDistributedLockHandle
    {
        public CancellationToken Lost => lost;

        public ValueTask<IDistributedLockHandle?> TryAcquireAsync(string name, CancellationToken ct)
            => ValueTask.FromResult<IDistributedLockHandle?>(this);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    // Makes each of the first two batches of the sealer's first run last three seal intervals on the test clock, the time after which a
    // heartbeat not beaten is stalled, and records liveness as each of them starts.
    private sealed class SlowBatches(IAuditRowSource inner, HealthCheckService health, StepClock clock, ConcurrentQueue<HealthStatus> liveness)
        : IAuditRowSource
    {
        public static void Register(IServiceCollection services, StepClock clock, ConcurrentQueue<HealthStatus> liveness)
        {
            var source = services.Last(descriptor => descriptor.ServiceType == typeof(IAuditRowSource)).ImplementationFactory!;
            services.AddScoped<IAuditRowSource>(provider =>
                new SlowBatches((IAuditRowSource)source(provider), provider.GetRequiredService<HealthCheckService>(), clock, liveness));
        }

        public async Task<IReadOnlyList<AuditRow>> NextBatchAsync(int maxRows, CancellationToken ct)
        {
            if (liveness.Count < 2)
            {
                var report = await health.CheckHealthAsync(registration => registration.Tags.Contains(YafHealthTags.Live), ct).ConfigureAwait(true);
                liveness.Enqueue(report.Status);
                await clock.StepAsync(TimeSpan.FromSeconds(15), ct).ConfigureAwait(true);
            }

            return await inner.NextBatchAsync(maxRows, ct).ConfigureAwait(true);
        }
    }

    // The test clock, from the start instant of TestClock. It counts the one-shot timers set since the last periodic timer, after
    // SingletonWorkerHostTests.CountingClock: the sealer sets its periodic timer inside its run before it first yields, and the worker host
    // sets a one-shot timer of one tick after each beat while the run goes on. A step the heartbeat has to survive comes only while the host
    // waits on that timer, and ends once the host has beaten at the new time and set its next one. It counts only one-shot timers due in
    // at most the host's tick of 5 s: the lease lock sets its own, a renewal delay of 10 s and an expiry of 30 s, and a renewal after the
    // step must not end the step before the host has set its timer.
    private sealed class StepClock() : FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero))
    {
        private static readonly TimeSpan s_hostTick = TimeSpan.FromSeconds(5);

        private int _oneShots;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = base.CreateTimer(callback, state, dueTime, period);
            if (period != Timeout.InfiniteTimeSpan)
            {
                Interlocked.Exchange(ref _oneShots, 0);
            }
            else if (dueTime <= s_hostTick)
            {
                Interlocked.Increment(ref _oneShots);
            }

            return timer;
        }

        public async Task StepAsync(TimeSpan by, CancellationToken ct)
        {
            await UntilAsync(() => Volatile.Read(ref _oneShots) >= 1, "the worker host waits on the clock", ct).ConfigureAwait(true);
            var set = Volatile.Read(ref _oneShots);
            Advance(by);
            await UntilAsync(() => Volatile.Read(ref _oneShots) > set, "the worker host waits on the clock again", ct).ConfigureAwait(true);
        }

        private static async Task UntilAsync(Func<bool> condition, string because, CancellationToken ct)
        {
            var started = System.GetTimestamp();
            while (!condition())
            {
                System.GetElapsedTime(started).Should().BeLessThan(TimeSpan.FromSeconds(30), because);
                ct.ThrowIfCancellationRequested();
                await Task.Yield();
            }
        }
    }
}
