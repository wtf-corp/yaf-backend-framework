using System.Collections.Concurrent;
using System.Data.Common;
using System.Threading.Channels;
using IntegrationTestApp;
using IntegrationTestApp.Workers;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using YAF.Application.Telemetry;
using YAF.Infrastructure.Workers;
using YAF.Testing.Integration;

namespace Testing.Integration.Tests.Workers;

// The acceptance of singleton workers on running hosts (07 §4, §5 item 4; 05 §11 "Pooling"; ADR-0047; plan 0032, T63). The hosts of a test share
// its database and its clock, which stands still unless the test moves it: a host that was refused the lock then asks again after five seconds.
// With ConnectionStrings:app-direct the lock is a session advisory lock, without it a lease row. Each test starts a factory of its own.
[Trait("Category", "Docker")]
public sealed class SingletonWorkerAcceptanceTests
{
    private const string DirectConnectionKey = "ConnectionStrings:app-direct";

    // How often a waiting host asks for the lock (SingletonWorkerHost).
    private static readonly TimeSpan s_tick = TimeSpan.FromSeconds(5);

    // A limit for waits that end at a signal; reached only when a test fails.
    private static readonly TimeSpan s_limit = TimeSpan.FromSeconds(60);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ThreeHosts_InAdvisoryLockMode_OneRuns()
    {
        using var app = await TestDatabase.StartAsync().ConfigureAwait(true);
        var hosts = await app.StartThreeHostsAsync(direct: true).ConfigureAwait(true);

        await app.TickUntilAsync(() => hosts.Count(host => host.Refusals > 1) == 2).ConfigureAwait(true);

        (await app.LeasesAsync().ConfigureAwait(true)).Should().Be(0, "the lock is no lease row");
        ShouldRunOnOneOnly(hosts);
    }

    [Fact]
    public async Task ThreeHosts_InLeaseMode_OneRuns()
    {
        using var app = await TestDatabase.StartAsync().ConfigureAwait(true);
        var hosts = await app.StartThreeHostsAsync(direct: false).ConfigureAwait(true);

        await app.TickUntilAsync(() => hosts.Count(host => host.Refusals > 1) == 2).ConfigureAwait(true);

        (await app.LeasesAsync().ConfigureAwait(true)).Should().Be(1, "the lock is a lease row");
        ShouldRunOnOneOnly(hosts);
    }

    // A host that stops releases its lock, so this one is cut off first, as KillAsync describes. The number of sessions the kill ended and the
    // time until the takeover show that it did not release: a released lease is taken after one tick, an abandoned one after its 30 seconds.
    [Theory]
    [InlineData(true, 1, 5)]
    [InlineData(false, 0, 30)]
    public async Task AnotherHost_TakesOverAfterTheHolderIsKilled(bool direct, int sessionsOfTheLock, int secondsUntilFree)
    {
        using var app = await TestDatabase.StartAsync().ConfigureAwait(true);
        var hosts = await app.StartThreeHostsAsync(direct).ConfigureAwait(true);
        var holder = hosts.Single(host => host.Holds);
        var others = hosts.Where(host => host != holder).ToList();
        var runsBesideTheHolder = others.Sum(host => host.Worker.Runs);

        var endedSessions = await app.KillAsync(holder).ConfigureAwait(true);
        var runsOfTheHolder = holder.Worker.Runs;
        var killedAt = app.Clock.Now;
        await app.TickUntilAsync(() => others.Any(host => host.Holds)).ConfigureAwait(true);
        var takenAfter = app.Clock.Now - killedAt;
        await app.TickUntilAsync(() => others.Any(host => !host.Holds && host.Refusals > 1)).ConfigureAwait(true);
        await UntilOneRunsAsync(others).ConfigureAwait(true);

        runsBesideTheHolder.Should().Be(0);
        endedSessions.Should().Be(sessionsOfTheLock);
        takenAfter.Should().BeGreaterThanOrEqualTo(TimeSpan.FromSeconds(secondsUntilFree));
        ShouldRunOnOneOnly(others);
        holder.Worker.Runs.Should().Be(runsOfTheHolder);
    }

    // This host keeps the app's own registration of the lock, which the log is about; the others have a watched one.
    [Theory]
    [InlineData(true, "a session advisory lock", "set")]
    [InlineData(false, "a lease row", "not set")]
    public async Task Mode_IsLoggedAtStart(bool direct, string mode, string directConnection)
    {
        using var app = await TestDatabase.StartAsync().ConfigureAwait(true);

        var logs = app.HostOf(direct).Services.GetFakeLogCollector().GetSnapshot();

        var record = logs.Should().ContainSingle(record => record.Id.Id == TelemetryCatalog.SingletonLockMode).Subject;
        record.GetStructuredStateValue("LockMode").Should().Be(mode);
        record.GetStructuredStateValue("DirectConnectionKey").Should().Be(DirectConnectionKey);
        record.GetStructuredStateValue("DirectConnectionState").Should().Be(directConnection);
    }

    // The one that runs was given the lock once; every other one has asked and was always refused.
    private static void ShouldRunOnOneOnly(IReadOnlyList<WorkerHost> hosts)
    {
        var running = hosts.Should().ContainSingle(host => host.Worker.Runs > 0).Subject;
        running.Grants.Should().Be(1);
        hosts.Where(host => host != running).Should().OnlyContain(host => host.Grants == 0 && host.Refusals > 1);
    }

    private static Task UntilOneRunsAsync(IReadOnlyList<WorkerHost> hosts) => Eventually.Async(
        () =>
        {
            hosts.Sum(host => host.Worker.Runs).Should().BePositive();
            return Task.CompletedTask;
        },
        s_limit,
        Ct);

    // The factory gives a test its container, migrated database, clock and keys. Its own host is stopped at once: only then is the connection
    // string known that the advisory-mode hosts need while their Program runs.
    private sealed class TestDatabase() : YafWebApplicationFactory<Program, TestAppContext>("app")
    {
        private readonly Contest _contest = new();
        private string _connectionString = null!;

        public static async Task<TestDatabase> StartAsync()
        {
            var app = new TestDatabase();
            await app.InitializeAsync().ConfigureAwait(true);
            app._connectionString = app.Services.GetRequiredService<IConfiguration>().GetConnectionString("app")!;
            await app.Services.GetRequiredService<IHost>().StopAsync(Ct).WaitAsync(s_limit, Ct).ConfigureAwait(true);
            return app;
        }

        // A host of the app in either mode, with the worker, which the app does not register itself. There is no pooler here, so the direct
        // connection is the main one under another key.
        public WebApplicationFactory<Program> HostOf(bool direct, Action<IServiceCollection>? configure = null) => WithWebHostBuilder(builder =>
        {
            if (direct)
            {
                builder.UseSetting(DirectConnectionKey, _connectionString);
            }

            builder.ConfigureTestServices(services =>
            {
                services.AddYafSingletonWorker<CountingWorker>();
                configure?.Invoke(services);
            });
        });

        // Returns once all three have asked for the lock at the same time and one runs the worker.
        public async Task<IReadOnlyList<WorkerHost>> StartThreeHostsAsync(bool direct)
        {
            WorkerHost[] hosts = [new(this, direct, _contest), new(this, direct, _contest), new(this, direct, _contest)];
            foreach (var _ in hosts)
            {
                (await _contest.AttemptEndedAsync(s_limit).ConfigureAwait(true)).Should().BeTrue("every host asks for the lock at its start");
            }

            hosts.Count(host => host.Holds).Should().Be(1, "one host is given the lock");
            await UntilOneRunsAsync(hosts).ConfigureAwait(true);
            return hosts;
        }

        // Moves the clock by a tick at a time, and after each lets the two hosts without the lock ask for it again. One that was not waiting on
        // the clock yet when it moved misses the tick and asks on the next.
        public async Task TickUntilAsync(Func<bool> condition)
        {
            for (var tick = 0; tick < 12 && !condition(); tick++)
            {
                Clock.Advance(s_tick);
                _ = await _contest.AttemptEndedAsync(s_tick).ConfigureAwait(true)
                    && await _contest.AttemptEndedAsync(s_tick).ConfigureAwait(true);
            }

            condition().Should().BeTrue("twelve ticks outlast an abandoned lease");
        }

        // Ends a host as the death of its process would: nothing it does from here on reaches the database. It begins no transaction, so it
        // neither renews nor deletes its lease. The session of its advisory lock is ended by the server, as when the socket of a dead process
        // closes, so it cannot unlock either; the call waits for the end of that session and returns how many there were. Only then is the host
        // stopped, so that its loop does not ask again. A lock of a transaction is never held by an idle session, so no other is ended.
        public async Task<long> KillAsync(WorkerHost host)
        {
            host.LoseDatabase();
            var ended = await CountAsync(
                """
                SELECT count(*) FILTER (WHERE pg_terminate_backend(pid, 20000)) FROM pg_locks JOIN pg_stat_activity USING (pid)
                WHERE locktype = 'advisory' AND datname = current_database() AND state = 'idle'
                """).ConfigureAwait(true);
            await host.StopAsync().WaitAsync(s_limit, Ct).ConfigureAwait(true);
            return ended;
        }

        public Task<long> LeasesAsync() => CountAsync($"SELECT count(*) FROM yaf_leases WHERE name = '{CountingWorker.WorkerName}'");

        // Runs the statement as the runtime role, which may end its own sessions.
        private async Task<long> CountAsync(string sql)
        {
            using var database = NpgsqlDataSource.Create(_connectionString);
            using var command = database.CreateCommand(sql);
            return (long)(await command.ExecuteScalarAsync(Ct).ConfigureAwait(true))!;
        }
    }

    // One of the three hosts. The worker is read at the start, since a host that has stopped may have disposed its services.
    private sealed class WorkerHost
    {
        private readonly WebApplicationFactory<Program> _factory;
        private readonly DatabaseConnection _database = new();
        private readonly ConcurrentQueue<bool> _attempts = new();

        public WorkerHost(TestDatabase app, bool direct, Contest contest)
        {
            _factory = app.HostOf(direct, services =>
            {
                var registered = services.Last(service => service.ServiceType == typeof(IDistributedLock));
                services.AddSingleton<IDistributedLock>(provider => new WatchedLock(
                    (IDistributedLock)(registered.ImplementationInstance
                        ?? ActivatorUtilities.CreateInstance(provider, registered.ImplementationType!)),
                    _attempts,
                    contest));
                services.ConfigureDbContext<TestAppContext>(options => options.AddInterceptors(_database));
            });
            Worker = _factory.Services.GetServices<ISingletonWorker>().OfType<CountingWorker>().Single();
        }

        public CountingWorker Worker { get; }

        public int Grants => _attempts.Count(granted => granted);

        public int Refusals => _attempts.Count(granted => !granted);

        public bool Holds => Grants > 0;

        public void LoseDatabase() => _database.Lose();

        public Task StopAsync() => _factory.Services.GetRequiredService<IHost>().StopAsync(Ct);
    }

    // The attempts of the three hosts at the lock. No first attempt is made before all three have come, so they compete for it in every run.
    private sealed class Contest
    {
        private readonly TaskCompletionSource _allCame = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Channel<bool> _ended = Channel.CreateUnbounded<bool>();
        private int _came;

        public Task ComeAsync(CancellationToken ct)
        {
            if (Interlocked.Increment(ref _came) == 3)
            {
                _allCame.SetResult();
            }

            return _allCame.Task.WaitAsync(s_limit, ct);
        }

        public void End() => _ended.Writer.TryWrite(true);

        // Waits for the end of one more attempt; false when none ended within the limit.
        public async Task<bool> AttemptEndedAsync(TimeSpan limit)
        {
            try
            {
                await _ended.Reader.WaitToReadAsync(Ct).AsTask().WaitAsync(limit, Ct).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                return false;
            }

            return _ended.Reader.TryRead(out _);
        }
    }

    // The app's own lock, with a record of whether each attempt of this host was granted.
    private sealed class WatchedLock(IDistributedLock inner, ConcurrentQueue<bool> attempts, Contest contest) : IDistributedLock
    {
        public async ValueTask<IDistributedLockHandle?> TryAcquireAsync(string name, CancellationToken ct)
        {
            await contest.ComeAsync(ct).ConfigureAwait(false);
            var handle = await inner.TryAcquireAsync(name, ct).ConfigureAwait(false);
            attempts.Enqueue(handle is not null);
            contest.End();
            return handle;
        }
    }

    // One host's way to the database through its context. Once lost, the host begins no transaction.
    private sealed class DatabaseConnection : DbTransactionInterceptor
    {
        private volatile bool _lost;

        public void Lose() => _lost = true;

        public override ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(
            DbConnection connection, TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result,
            CancellationToken cancellationToken = default) =>
            _lost ? throw new InvalidOperationException("The host has lost its database.") : ValueTask.FromResult(result);
    }
}
