using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using Persistence.EfCore.PostgreSql.Tests.Tenancy;
using YAF.Application;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Application.Security;
using YAF.Application.Telemetry;
using YAF.Core.Ids;
using YAF.Infrastructure.Workers;
using YAF.Persistence.EfCore.Audit;
using YAF.Persistence.EfCore.Migrator;
using YAF.Persistence.EfCore.PostgreSql;
using YAF.Testing;
using YAF.Testing.Integration;
using static Persistence.EfCore.PostgreSql.Tests.Protection.RepositoryProtectionTests;

namespace Persistence.EfCore.PostgreSql.Tests.Audit;

// The sealer links committed audit rows into each tenant's hash chain in commit-safe order and only appends (05 §7, Hash chain; 12 §4;
// 09 §1 S7; plan 0023, T44). A snapshot's xmin is held back by a transaction open anywhere on the server, so the class has a container of
// its own; each test runs as the runtime role in a database of its own, with writers of two tenants.
[Trait("Category", "Docker")]
[Control("S10")]
public sealed class AuditSealerTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _first = TenantId.New();
    private readonly TenantId _second = TenantId.New();
    private readonly KeyValuePair<string, string?>[] _keys = Instance<CourseContext>.NewRingKeys();

    [Fact]
    public async Task SealOnce_ConcurrentWriters_ChainsEachTenantInCommitOrder()
    {
        var connection = await NewDatabaseAsync();
        using var first = Writer(connection, _first);
        using var second = Writer(connection, _second);
        using var sealer = Sealer(connection);
        var writes = Task.WhenAll(Enumerable.Range(0, 24).Select(i => SaveCourseAsync(i % 2 == 0 ? first : second, $"Course {i}")));

        await Task.WhenAll(writes, SealWhileAsync(sealer, writes));
        await SealAsync(sealer);

        (await ChainAsync(first), await ChainAsync(second)).Should().Be((12, 12));
    }

    [Fact]
    public async Task Seal_RereadRow_HashesTheSame()
    {
        var connection = await NewDatabaseAsync();
        using var writer = Writer(connection, _first);
        using var sealer = Sealer(connection);
        await SaveCourseAsync(writer, "Hashed");

        await SealAsync(sealer);

        var row = (await RowsAsync(writer)).Single();
        var seal = (await SealsAsync(writer)).Single();
        (seal.AuditId, seal.OccurredAt, seal.TenantId, seal.Sequence, seal.PrevHash, seal.Hash)
            .Should().Be((row.Id, row.OccurredAt, _first.Value, 1L, AuditChain.Genesis, AuditChain.Hash(AuditChain.Genesis, row)));
    }

    [Fact]
    public async Task Seal_UpdatesNothingInPlace()
    {
        var connection = await NewDatabaseAsync();
        using var writer = Writer(connection, _first);
        using var sealer = Sealer(connection);
        await SaveCourseAsync(writer, "Sealed first");
        await SealAsync(sealer);
        var rowsBefore = await RowsAsync(writer);
        var sealsBefore = await SealsAsync(writer);
        await SaveCourseAsync(writer, "Sealed second");

        await SealAsync(sealer);

        var rowsAfter = await RowsAsync(writer);
        var sealsAfter = await SealsAsync(writer);
        (rowsAfter.Take(1), sealsAfter.Take(1)).Should().BeEquivalentTo((rowsBefore, sealsBefore));
        sealsAfter[1].Should().BeEquivalentTo(new { Sequence = 2L, PrevHash = sealsBefore[0].Hash, AuditId = rowsAfter[1].Id });
    }

    [Fact]
    public async Task Seal_IsOneSpanWithSealedRows()
    {
        var connection = await NewDatabaseAsync();
        using var writer = Writer(connection, _first);
        using var sealer = Sealer(connection);
        await SaveCourseAsync(writer, "One");
        await SaveCourseAsync(writer, "Two");
        using var spans = new SealSpans();

        await SealAsync(sealer);

        spans.Recorded.Should().ContainSingle().Which.GetTagItem("yaf.audit.sealed_rows").Should().Be(2);
    }

    [Fact]
    public async Task Seal_TwoInstances_NeverSealTheSameRow()
    {
        var connection = await NewDatabaseAsync();
        using var first = Writer(connection, _first);
        using var second = Writer(connection, _second);
        using var sealerA = Sealer(connection);
        using var sealerB = Sealer(connection);
        var writes = Task.WhenAll(Enumerable.Range(0, 24).Select(i => SaveCourseAsync(i % 2 == 0 ? first : second, $"Course {i}")));

        await Task.WhenAll(writes, SealWhileAsync(sealerA, writes), SealWhileAsync(sealerB, writes));
        await Task.WhenAll(SealAsync(sealerA), SealAsync(sealerB));
        await SealAsync(sealerA);

        (await ChainAsync(first), await ChainAsync(second)).Should().Be((12, 12));
    }
    // The sealer is the singleton worker yaf.audit-sealer, run by the worker host, not a hosted service of its own (07 §4, amendment of
    // 2026-12-17; plan 0033, T28). Its first run starts when the host takes the lock, so a row committed before the start is sealed without
    // the clock moving.
    [Fact]
    public async Task Host_SealsThroughTheSingletonWorkerNamedYafAuditSealer()
    {
        var connection = await NewDatabaseAsync();
        using var writer = Writer(connection, _first);
        using var services = ServiceHost(connection, builder => builder.Services.AddYafApplication(_ => { }));
        var host = WorkerHost(services);
        await SaveCourseAsync(writer, "Before the start");

        await host.StartAsync(_ct);

        await Eventually.Async(async () => (await SealsAsync(writer).ConfigureAwait(true)).Should().HaveCount(1), TimeSpan.FromSeconds(30), _ct);
        await host.StopAsync(_ct);
        services.GetServices<ISingletonWorker>().Should().ContainSingle(worker => worker.Name == "yaf.audit-sealer");
        services.GetServices<IHostedService>().Should().NotContain(hosted => hosted.GetType().Name.StartsWith("AuditSealer", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Holder_OpensOneElevationForAsLongAsItHoldsTheLock()
    {
        var connection = await NewDatabaseAsync();
        using var writer = Writer(connection, _first);
        var recorder = new Recorder();
        using var services = ServiceHost(connection, builder =>
        {
            builder.Services.AddSingleton<ISecurityEventRecorder>(recorder);
            builder.Services.AddYafApplication(_ => { });
        });
        var clock = (FakeTimeProvider)services.GetRequiredService<TimeProvider>();
        var host = WorkerHost(services);
        await host.StartAsync(_ct);

        await SealAfterNextIntervalAsync(writer, clock, "First", 1);
        await SealAfterNextIntervalAsync(writer, clock, "Second", 2);
        await SealAfterNextIntervalAsync(writer, clock, "Third", 3);
        await host.StopAsync(_ct);

        var elevations = recorder.Events.Where(e => e.Reason == "audit-sealer").Select(e => e.Type);
        elevations.Should().Equal(SecurityEventTypes.ElevationStarted, SecurityEventTypes.ElevationEnded);
    }

    // A migrator host passes its start checks and seals nothing: the worker host runs no worker there.
    [Fact]
    public async Task MigratorHost_SealsNothingAndStarts()
    {
        using var services = ServiceHost("Host=localhost;Database=none", builder =>
        {
            builder.Services.AddYafApplication(_ => { });
            builder.Services.AddHostedService<MigratorWorker<CourseContext>>();
        });
        var host = WorkerHost(services);

        foreach (var validator in services.GetServices<IAsyncStartupValidator>())
        {
            await validator.ValidateAsync(_ct);
        }

        await host.StartAsync(_ct);
        await host.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10), _ct);
        host.ExecuteTask.IsCompletedSuccessfully.Should().BeTrue();
        services.GetRequiredService<FakeLogCollector>().GetSnapshot().Should().NotContain(record => record.Id.Id == TelemetryCatalog.SealerFailed);
    }

    // Each run of the worker on a host without the execution context services of AddYafApplication returns at once; only the first says so.
    [Fact]
    public async Task HostWithoutExecutionContextServices_LogsOnceThatItDoesNotSeal()
    {
        using var services = ServiceHost("Host=localhost;Database=none", builder =>
            builder.Services.AddSingleton<IExecutionContextAccessor>(FakeExecutionContext.ForUser(UserId.New(), _first)));
        var worker = Worker(services);

        await worker.RunAsync(_ct);
        await worker.RunAsync(_ct);
        await worker.RunAsync(_ct);

        services.GetRequiredService<FakeLogCollector>().GetSnapshot().Where(record => record.Id.Id == TelemetryCatalog.SealerFailed)
            .Should().ContainSingle().Which.Level.Should().Be(LogLevel.Warning);
    }

    // A pass that fails is logged by the exception's type, never its message, and the run goes on: the next interval seals (12 §2 rule 3).
    [Fact]
    public async Task FailedRun_IsLoggedByTypeAndTheNextIntervalSeals()
    {
        var connection = await NewDatabaseAsync();
        using var writer = Writer(connection, _first);
        var failures = new FailFirst();
        using var services = ServiceHost(
            connection,
            builder => builder.Services.AddYafApplication(_ => { }),
            builder => builder.Services.AddScoped<IAuditSealer>(provider => new FailingSealer(
                new AuditChainSealer(provider.GetRequiredService<CourseContext>(), provider.GetRequiredService<IAuditRowSource>()), failures)));
        var clock = (FakeTimeProvider)services.GetRequiredService<TimeProvider>();
        var host = WorkerHost(services);
        await SaveCourseAsync(writer, "Sealed late");
        await host.StartAsync(_ct);
        await Eventually.Async(() => Task.FromResult(Failed(services).Should().ContainSingle()), TimeSpan.FromSeconds(30), _ct);

        clock.Advance(new AuditOptions().SealInterval);

        await Eventually.Async(async () => (await SealsAsync(writer).ConfigureAwait(true)).Should().HaveCount(1), TimeSpan.FromSeconds(30), _ct);
        await host.StopAsync(_ct);
        var record = Failed(services).Should().ContainSingle().Subject;
        (record.Level, record.Message.Contains(typeof(InvalidOperationException).ToString(), StringComparison.Ordinal))
            .Should().Be((LogLevel.Error, true));
        services.GetRequiredService<FakeLogCollector>().GetSnapshot()
            .Should().NotContain(r => r.Message.Contains("attendee-0001", StringComparison.Ordinal) || r.Exception != null);
    }

    // An exception that reaches the worker's run once the host stops is logged by its type only, never with its message or the exception, and
    // does not reach the worker host, which would log it as a failure of the worker (12 §2 rule 3; 05 §7; plan 0029, Q2).
    [Fact]
    public async Task Service_ExceptionDuringStop_IsLoggedByTypeOnly()
    {
        var connection = await NewDatabaseAsync();
        var sealer = new SealerThatFailsOnStop();
        using var services = ServiceHost(
            connection,
            builder => builder.Services.AddYafApplication(_ => { }),
            builder => builder.Services.AddScoped<IAuditSealer>(_ => sealer));
        var host = WorkerHost(services);
        await host.StartAsync(_ct);
        await sealer.Entered.WaitAsync(TimeSpan.FromSeconds(30), _ct);

        await host.StopAsync(_ct);

        host.ExecuteTask!.IsCompletedSuccessfully.Should().BeTrue();
        var logs = services.GetRequiredService<FakeLogCollector>().GetSnapshot();
        var record = logs.Should().ContainSingle(r => r.Id.Id == TelemetryCatalog.SealerFailed).Subject;
        (record.Level, record.Message.Contains(typeof(InvalidOperationException).ToString(), StringComparison.Ordinal))
            .Should().Be((LogLevel.Error, true));
        logs.Should().NotContain(r => r.Id.Id == TelemetryCatalog.SingletonWorkerFailed);
        logs.Should().NotContain(r => r.Message.Contains("attendee-0001", StringComparison.Ordinal) || r.Exception != null);
    }

    // The host of the singleton workers, internal to YAF.Infrastructure; it runs the sealer while it holds the lock yaf.audit-sealer.
    private static BackgroundService WorkerHost(IServiceProvider services)
        => services.GetServices<IHostedService>().OfType<BackgroundService>().Single(hosted => hosted.GetType().Name == "SingletonWorkerHost");

    private static ISingletonWorker Worker(IServiceProvider services)
        => services.GetServices<ISingletonWorker>().Single(worker => worker.Name == "yaf.audit-sealer");

    private static IReadOnlyList<FakeLogRecord> Failed(IServiceProvider services)
        => [.. services.GetRequiredService<FakeLogCollector>().GetSnapshot().Where(record => record.Id.Id == TelemetryCatalog.SealerFailed)];

    // Commits a row, moves the clock by one interval and waits until the run has sealed it.
    private async Task SealAfterNextIntervalAsync(Instance<CourseContext> writer, FakeTimeProvider clock, string title, int seals)
    {
        await Eventually.Async(async () => (await SealsAsync(writer).ConfigureAwait(true)).Should().HaveCount(seals - 1), TimeSpan.FromSeconds(30), _ct)
            .ConfigureAwait(true);
        await SaveCourseAsync(writer, title).ConfigureAwait(true);
        clock.Advance(new AuditOptions().SealInterval);
        await Eventually.Async(async () => (await SealsAsync(writer).ConfigureAwait(true)).Should().HaveCount(seals), TimeSpan.FromSeconds(30), _ct)
            .ConfigureAwait(true);
    }

    private async Task<string> NewDatabaseAsync() => (await IsolationHost.CreateAsync(postgres, _ct).ConfigureAwait(true)).ConnectionString;

    private Instance<CourseContext> Writer(string connection, TenantId tenant) => new(connection, tenant, _keys, new TestClock().TimeProvider);

    // A host whose scopes act as the system principal, as the sealer's do.
    private Instance<CourseContext> Sealer(string connection) => new(
        connection,
        _first,
        _keys,
        new TestClock().TimeProvider,
        services => services.AddSingleton<IExecutionContextAccessor>(FakeExecutionContext.ForSystem("audit-sealer", _first)));

    // The services of AddYafPostgres for the course context with what the test adds before and replaces after them, as a service registers
    // them; scopes are validated.
    private ServiceProvider ServiceHost(string connection, Action<HostApplicationBuilder> configure, Action<HostApplicationBuilder>? replace = null)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
        builder.Configuration.AddInMemoryCollection(
        [
            KeyValuePair.Create<string, string?>("ConnectionStrings:courses", connection),
            KeyValuePair.Create<string, string?>("ConnectionStrings:courses-migrator", connection),
        ]);
        builder.Configuration.AddInMemoryCollection(_keys);
        builder.Logging.AddFakeLogging();
        builder.Services.AddSingleton(new TestClock().TimeProvider);
        configure(builder);
        builder.AddYafPostgres<CourseContext>("courses");
        replace?.Invoke(builder);
        return builder.Services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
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

    // Seals once in a scope of the sealer host, inside a cross-tenant elevation, as the service does.
    private async Task<int> SealAsync(Instance<CourseContext> sealer)
    {
        using var scope = sealer.CreateScope();
        var elevation = await scope.ServiceProvider.GetRequiredService<ITenantElevation>().CrossTenantAsync("audit-sealer", _ct).ConfigureAwait(true);
        await using (elevation.ConfigureAwait(true))
        {
            return await scope.ServiceProvider.GetRequiredService<IAuditSealer>().SealAsync(_ct).ConfigureAwait(true);
        }
    }

    // Seals again and again until the writes have finished.
    private async Task SealWhileAsync(Instance<CourseContext> sealer, Task writes)
    {
        while (!writes.IsCompleted)
        {
            await SealAsync(sealer).ConfigureAwait(true);
        }
    }

    // The tenant's audit rows in commit-safe order, as the sealer takes them: by transaction id, then by id as PostgreSQL orders uuids.
    private Task<List<AuditRow>> RowsAsync(Instance<CourseContext> writer) => writer.ReadAsync(async (db, _) =>
        (await db.AuditRows.AsNoTracking().ToListAsync(_ct).ConfigureAwait(true))
        .OrderBy(row => row.XactId).ThenBy(row => row.Id.ToString("N"), StringComparer.Ordinal).ToList());

    private Task<List<AuditSealRow>> SealsAsync(Instance<CourseContext> writer)
        => writer.ReadAsync((db, _) => db.AuditSeals.AsNoTracking().OrderBy(seal => seal.Sequence).ToListAsync(_ct));

    // Checks that the tenant's seals link every audit row once, in commit-safe order, each to the previous hash; returns their number.
    private async Task<int> ChainAsync(Instance<CourseContext> writer)
    {
        var rows = await RowsAsync(writer).ConfigureAwait(true);
        var seals = await SealsAsync(writer).ConfigureAwait(true);
        seals.Select(seal => seal.AuditId).Should().Equal(rows.Select(row => row.Id));
        seals.Select(seal => seal.Sequence).Should().Equal(Enumerable.Range(1, rows.Count).Select(i => (long)i));
        seals.Select(seal => seal.PrevHash).Should().Equal(seals.Select(seal => seal.Hash).SkipLast(1).Prepend(AuditChain.Genesis));
        seals.Select(seal => seal.Hash).Should().Equal(rows.Zip(seals, (row, seal) => AuditChain.Hash(seal.PrevHash, row)));
        return seals.Count;
    }

    // Counts the passes of the sealer across the runs' scopes; only the first fails.
    private sealed class FailFirst
    {
        private int _passes;

        public bool IsFirst() => Interlocked.Increment(ref _passes) == 1;
    }

    // A sealer whose first pass throws an exception whose message holds a value; the others seal.
    private sealed class FailingSealer(IAuditSealer inner, FailFirst failures) : IAuditSealer
    {
        public Task<int> SealAsync(CancellationToken ct)
            => failures.IsFirst() ? throw new InvalidOperationException("attendee-0001@example.test") : inner.SealAsync(ct);
    }

    // A sealer whose run waits until the host stops and then throws an exception whose message holds a value.
    private sealed class SealerThatFailsOnStop : IAuditSealer
    {
        private readonly TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Entered => _entered.Task;

        public async Task<int> SealAsync(CancellationToken ct)
        {
            _entered.TrySetResult();
            try
            {
                await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw new InvalidOperationException("attendee-0001@example.test");
            }

            return 0;
        }
    }

    private sealed class Recorder : ISecurityEventRecorder
    {
        private readonly ConcurrentQueue<SecurityEvent> _events = new();

        public IReadOnlyList<SecurityEvent> Events => [.. _events];

        public void Record(SecurityEvent securityEvent) => _events.Enqueue(securityEvent);
    }

    // Records the seal spans of the trace this test starts.
    private sealed class SealSpans : IDisposable
    {
        private readonly Activity _test = new Activity("audit-sealer-test").Start();
        private readonly ConcurrentQueue<Activity> _recorded = new();
        private readonly ActivityListener _listener;

        public SealSpans()
        {
            var trace = _test.TraceId;
            _listener = new ActivityListener
            {
                ShouldListenTo = source => source.Name == TelemetryCatalog.PersistenceEfCoreSource,
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
                ActivityStopped = activity =>
                {
                    if (activity.OperationName == TelemetryCatalog.AuditSealSpan && activity.TraceId == trace)
                    {
                        _recorded.Enqueue(activity);
                    }
                },
            };
            ActivitySource.AddActivityListener(_listener);
        }

        public IReadOnlyList<Activity> Recorded => [.. _recorded];

        public void Dispose()
        {
            _listener.Dispose();
            _test.Dispose();
        }
    }
}
