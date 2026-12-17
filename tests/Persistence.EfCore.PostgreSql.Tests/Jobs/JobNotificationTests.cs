using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Npgsql;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using Persistence.EfCore.PostgreSql.Tests.Jobs.Fixtures;
using Persistence.EfCore.PostgreSql.Tests.Messaging.OutboxFixtures;
using YAF.Application;
using YAF.Application.Context;
using YAF.Application.Jobs;
using YAF.Application.Registration;
using YAF.Application.Telemetry;
using YAF.Application.UnitOfWork;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Infrastructure.Health;
using YAF.Infrastructure.Jobs;
using YAF.Infrastructure.Messaging;
using YAF.Persistence.EfCore;
using YAF.Persistence.EfCore.Jobs;
using YAF.Persistence.EfCore.Messaging;
using YAF.Persistence.EfCore.Migrator;
using YAF.Persistence.EfCore.PostgreSql;
using YAF.Persistence.EfCore.PostgreSql.Jobs;
using YAF.Testing;
using YAF.Testing.Integration;

namespace Persistence.EfCore.PostgreSql.Tests.Jobs;

// The runners' wake-up across instances (07 §1.1, wake-up mirrors the outbox; 05 §10; ADR-0047; plan 0032, T46): the jobs' registration of the
// channel listener listens for NOTIFY yaf_jobs on ConnectionStrings:<name>-direct only and wakes the host's runners through their local signal,
// and the notifier sends it after a commit that scheduled a job. The hosts' clock stands still and their poll interval is ten minutes, so a job
// claimed comes from a notification, never from a poll. Another instance is a second host on the same database that is built and never
// started, so that its own runners claim nothing.
[Collection(YafCollections.Global)]
[Trait("Category", "Docker")]
public sealed class JobNotificationTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private static readonly TimeSpan s_pollInterval = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan s_wakeUp = TimeSpan.FromSeconds(5);

    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TestClock _clock = new();

    // Set by the runners' store when queue default claims nothing (ProbedStore), and when it claims a job.
    private readonly TaskCompletionSource _idle = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _claimed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    [Fact]
    public async Task WithTheDirectConnection_ACommitWakesAnotherInstance()
    {
        var database = await CreateDatabaseAsync();
        using var listening = JobsHost(database, direct: true);
        await listening.StartAsync(_ct);
        await IdleAndListeningAsync(database);
        using var scheduling = JobsHost(database, direct: true, user: FakeExecutionContext.ForUser(UserId.New(), TenantId.New()));

        (await ScheduleAsync(scheduling)).ShouldSucceed();

        await _claimed.Task.WaitAsync(s_wakeUp, _ct);
        await listening.StopAsync(_ct);
    }

    [Fact]
    public async Task WithoutIt_TheRunnerPollsAndSaysSo()
    {
        var database = await CreateDatabaseAsync();
        using var host = JobsHost(database, direct: false);

        await host.StartAsync(_ct);
        await Listener(host.Services).ExecuteTask!.WaitAsync(s_timeout, _ct);

        WakeUpModes(host.Services).Should().Equal("polling");
        (await ListenerPidAsync(database, "yaf_jobs")).Should().BeNull();
        host.Services.GetRequiredService<IJobSignal>().Should().NotBeOfType<JobsWakeUp.Notifier>();
        await host.StopAsync(_ct);
    }

    [Fact]
    public async Task LostConnection_IsLoggedByTypeAndListenedForAgain()
    {
        var database = await CreateDatabaseAsync();
        using var host = JobsHost(database, direct: true);
        await host.StartAsync(_ct);
        var first = await ListeningAsync(database, "yaf_jobs");

        await TerminateAsync(database, first);

        // The listener listens again after a poll interval on the host's clock, so the clock moves until another session listens.
        await Eventually.Async(
            async () =>
            {
                _clock.Advance(s_pollInterval);
                (await ListenerPidAsync(database, "yaf_jobs").ConfigureAwait(true)).Should().NotBeNull().And.NotBe(first);
            },
            s_timeout,
            _ct);
        var failure = Logs(host.Services).First(record => record.Id.Id == TelemetryCatalog.JobsListenerFailed);
        failure.Level.Should().Be(LogLevel.Warning);
        failure.Exception.Should().BeNull();
        failure.GetStructuredStateValue("ExceptionType").Should().NotBeNullOrEmpty();
        await host.StopAsync(_ct);
    }

    [Fact]
    public async Task ReceivedNotification_SendsNoneInTurn()
    {
        var database = await CreateDatabaseAsync();
        var sent = new CountingSignal();
        using var listening = JobsHost(database, direct: true, configure: builder => builder.Services.Replace(ServiceDescriptor.Singleton<IJobSignal>(sent)));
        await listening.StartAsync(_ct);
        await IdleAndListeningAsync(database);

        // Without the direct connection the scheduling host sends no notification, so the one that wakes the runner is the test's.
        using var scheduling = JobsHost(database, direct: false, user: FakeExecutionContext.ForUser(UserId.New(), TenantId.New()));
        (await ScheduleAsync(scheduling)).ShouldSucceed();
        await ScalarAsync(database, connection => new("NOTIFY yaf_jobs", connection));

        await _claimed.Task.WaitAsync(s_wakeUp, _ct);
        sent.Count.Should().Be(0);
        await listening.StopAsync(_ct);
    }

    [Fact]
    public async Task Listener_BeatsItsHeartbeat()
    {
        var database = await CreateDatabaseAsync();
        using var host = JobsHost(database, direct: true);
        await host.StartAsync(_ct);
        await ListeningAsync(database, "yaf_jobs");

        var register = () => host.Services.GetRequiredService<IHeartbeatRegistry>().Register("yaf.jobs-listener", TimeSpan.FromSeconds(1));

        register.Should().Throw<InvalidOperationException>();
        await host.StopAsync(_ct);
    }

    [Fact]
    public async Task HostWithoutJobs_HasNoListener()
    {
        var database = await CreateDatabaseAsync();
        using var host = JobsHost(database, direct: true, jobs: false);

        await host.StartAsync(_ct);
        await Listener(host.Services).ExecuteTask!.WaitAsync(s_timeout, _ct);

        WakeUpModes(host.Services).Should().BeEmpty();
        (await ListenerPidAsync(database, "yaf_jobs")).Should().BeNull();
        await host.StopAsync(_ct);
    }

    [Fact]
    public async Task OutboxAndJobs_ListenSideBySide()
    {
        var database = await CreateDatabaseAsync();
        using var host = JobsHost(database, direct: true, outbox: true);
        await host.StartAsync(_ct);

        var jobs = await ListeningAsync(database, "yaf_jobs");
        var outbox = await ListeningAsync(database, "yaf_outbox");

        jobs.Should().NotBe(outbox);
        WakeUpModes(host.Services).Should().Equal("notifications");
        Logs(host.Services).Where(record => record.Id.Id == TelemetryCatalog.OutboxWakeUpMode)
            .Select(record => record.GetStructuredStateValue("WakeUpMode")).Should().Equal("notifications");
        await host.StopAsync(_ct);
    }

    [Fact]
    public async Task TwoJobsContexts_NotifyTheDatabaseOfTheContextUseJobsNames()
    {
        var first = await CreateDatabaseAsync();
        var second = await CreateDatabaseAsync();
        var firstListening = await ListenAsync(first);
        await using var firstConnection = firstListening.ConfigureAwait(true);
        var secondListening = await ListenAsync(second);
        await using var secondConnection = secondListening.ConfigureAwait(true);

        // UseJobs names CourseContext, registered first; the other context that implements IJobsDbContext is registered second.
        using var scheduling = JobsHost(first, direct: true, user: FakeExecutionContext.ForUser(UserId.New(), TenantId.New()), configure: builder =>
        {
            builder.Configuration.AddInMemoryCollection([
                KeyValuePair.Create<string, string?>("ConnectionStrings:other", second.RuntimeConnectionString),
                KeyValuePair.Create<string, string?>("ConnectionStrings:other-direct", second.RuntimeConnectionString),
            ]);
            builder.AddYafPostgres<OtherJobsContext>("other");
        });
        using (var scope = scheduling.Services.CreateScope())
        using (var other = new OtherJobsContext(
            scope.ServiceProvider.GetRequiredService<DbContextOptions<OtherJobsContext>>(), scope.ServiceProvider.GetRequiredService<IYafDbContextServices>()))
        {
            other.Database.GetDbConnection().Database.Should().Be(new NpgsqlConnectionStringBuilder(second.RuntimeConnectionString).Database);
        }

        (await ScheduleAsync(scheduling)).ShouldSucceed();

        (await firstListening.WaitAsync(s_wakeUp, _ct)).Should().BeTrue("the jobs are in the database of the context UseJobs names");
        (await secondListening.WaitAsync(TimeSpan.FromSeconds(1), _ct)).Should().BeFalse();
    }

    [Fact]
    public async Task MigratorHost_RunsNoListener()
    {
        using var host = JobsHost(
            new YafTestDatabase("Host=localhost;Database=none", "Host=localhost;Database=none", "none"),
            direct: true,
            configure: builder => builder.Services.AddHostedService<MigratorWorker<CourseContext>>());
        var listener = Listener(host.Services);

        await listener.StartAsync(_ct);
        await listener.ExecuteTask!.WaitAsync(s_timeout, _ct);

        listener.ExecuteTask.IsCompletedSuccessfully.Should().BeTrue();
        WakeUpModes(host.Services).Should().BeEmpty();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NotifierWins_InEitherCallOrder(bool jobsFirst)
    {
        using var host = JobsHost(
            new YafTestDatabase("Host=localhost;Database=none", "Host=localhost;Database=none", "none"), direct: true, jobsFirst: jobsFirst);

        host.Services.GetRequiredService<IJobSignal>().Should().BeOfType<JobsWakeUp.Notifier>();
    }

    private static JobsWakeUp.Listener Listener(IServiceProvider services)
        => services.GetServices<IHostedService>().OfType<JobsWakeUp.Listener>().Single();

    private static IReadOnlyList<FakeLogRecord> Logs(IServiceProvider services) => services.GetRequiredService<FakeLogCollector>().GetSnapshot();

    // The wake-up modes of the runners the host logged with 2015, in order.
    private static IEnumerable<string?> WakeUpModes(IServiceProvider services) => Logs(services)
        .Where(record => record.Id.Id == TelemetryCatalog.JobsWakeUpMode)
        .Select(record => record.GetStructuredStateValue("WakeUpMode"));

    private Task<YafTestDatabase> CreateDatabaseAsync()
        => MigratedDatabase.CreateAsync(postgres, $"jobnotify_{Guid.CreateVersion7():N}", _ct);

    // A service of the test model with AddYafJobs and UseJobs unless jobs is false, and the outbox and its relay when outbox is true; with
    // ConnectionStrings:courses-direct, the runtime role's connection, when direct is true. With a user, every scope runs as that user, for a
    // host that only schedules; without one, the runners' store is probed. With jobsFirst, AddYafJobs comes before AddYafPostgres, without
    // UseJobs, which needs the context registered.
    private IHost JobsHost(
        YafTestDatabase database,
        bool direct,
        bool jobs = true,
        bool outbox = false,
        FakeExecutionContext? user = null,
        Action<HostApplicationBuilder>? configure = null,
        bool jobsFirst = false)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
        builder.Configuration.AddInMemoryCollection([
            KeyValuePair.Create<string, string?>("ConnectionStrings:courses", database.RuntimeConnectionString),
            KeyValuePair.Create("ConnectionStrings:courses-direct", direct ? database.RuntimeConnectionString : null),
            KeyValuePair.Create<string, string?>("Jobs:PollInterval", s_pollInterval.ToString()),
            KeyValuePair.Create<string, string?>("Outbox:PollInterval", s_pollInterval.ToString()),
            KeyValuePair.Create<string, string?>("Messaging:App", "tests"),
            KeyValuePair.Create<string, string?>("Messaging:Service", "courses"),
            KeyValuePair.Create<string, string?>("Messaging:Transport", "InMemory"),
            KeyValuePair.Create<string, string?>("Messaging:Topology", "Provision"),
        ]);
        builder.Logging.AddFakeLogging();
        if (user is not null)
        {
            builder.Services.AddSingleton<IExecutionContextAccessor>(user);
        }

        builder.Services.AddSingleton(_clock.TimeProvider);
        builder.Services.AddYafApplication(_ => { });
        TestKeys.AddTo(builder);
        if (jobsFirst)
        {
            builder.AddYafJobs(_ => { });
        }

        builder.AddYafPostgres<CourseContext>("courses");
        if (jobs && !jobsFirst)
        {
            builder.Services.AddSingleton(JobHandlerRegistration.Create<CourseReminder, CourseReminderHandler>());
            builder.AddYafJobs(jobsBuilder => jobsBuilder.UseJobs<CourseContext>());
            if (user is null)
            {
                var store = builder.Services.Single(descriptor => descriptor.ServiceType == typeof(IJobStore));
                builder.Services.Remove(store);
                builder.Services.AddScoped<IJobStore>(provider => new ProbedStore((IJobStore)store.ImplementationFactory!(provider), _idle, _claimed));
            }
        }

        if (outbox)
        {
            builder.AddYafMessaging(messaging => messaging
                .UseOutbox<CourseContext>()
                .PublishEventsFrom(typeof(CourseAnnouncedV1).Assembly)
                .UseTransportFromConfiguration());
        }

        configure?.Invoke(builder);
        return builder.Build();
    }

    // Schedules a reminder of a new course in a unit of work of a scope of its own, which commits.
    private async Task<Result> ScheduleAsync(IHost host)
    {
        var scope = host.Services.CreateAsyncScope();
        await using (scope.ConfigureAwait(true))
        {
            var services = scope.ServiceProvider;
            return await services.GetRequiredService<IUnitOfWork>().ExecuteAsync(
                _ =>
                {
                    services.GetRequiredService<IJobScheduler>().Schedule(new CourseReminder(Guid.CreateVersion7()));
                    return ValueTask.FromResult(Result.Success());
                },
                _ct).ConfigureAwait(true);
        }
    }

    // Waits until the runner of queue default has claimed once, finding nothing, so that it waits for a signal or its poll, and until the
    // listener's session listens.
    private async Task IdleAndListeningAsync(YafTestDatabase database)
    {
        await _idle.Task.WaitAsync(s_timeout, _ct).ConfigureAwait(true);
        await ListeningAsync(database, "yaf_jobs").ConfigureAwait(true);
    }

    // Waits until a session of the test database listens on the channel, and returns its process id.
    private async Task<int> ListeningAsync(YafTestDatabase database, string channel)
    {
        int? pid = null;
        await Eventually.Async(
            async () =>
            {
                pid = await ListenerPidAsync(database, channel).ConfigureAwait(true);
                pid.Should().NotBeNull();
            },
            s_timeout,
            _ct).ConfigureAwait(true);
        return pid!.Value;
    }

    // Opens a session of the test database as the server's superuser that listens on yaf_jobs; WaitAsync on it says whether a notification came.
    private async Task<NpgsqlConnection> ListenAsync(YafTestDatabase database)
    {
        var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(postgres.ConnectionString)
        {
            Database = new NpgsqlConnectionStringBuilder(database.RuntimeConnectionString).Database,
        }.ConnectionString);
        await connection.OpenAsync(_ct).ConfigureAwait(true);
        var listen = new NpgsqlCommand("LISTEN yaf_jobs", connection);
        await using (listen.ConfigureAwait(true))
        {
            await listen.ExecuteNonQueryAsync(_ct).ConfigureAwait(true);
        }

        return connection;
    }

    private Task<object?> TerminateAsync(YafTestDatabase database, int pid) => ScalarAsync(
        database, connection => new("SELECT pg_terminate_backend($1)", connection) { Parameters = { new() { Value = pid } } });

    // The process id of the session of the test database whose last command was LISTEN on the channel, if one is connected.
    private async Task<int?> ListenerPidAsync(YafTestDatabase database, string channel) => await ScalarAsync(database, connection => new(
        "SELECT pid FROM pg_stat_activity WHERE datname = current_database() AND query = 'LISTEN ' || $1", connection)
    {
        Parameters = { new() { Value = channel } },
    }).ConfigureAwait(true) as int?;

    // Runs the command it creates on the test database as the server's superuser, which sees every session, and returns the first column of
    // its first row.
    private async Task<object?> ScalarAsync(YafTestDatabase database, Func<NpgsqlConnection, NpgsqlCommand> create)
    {
        var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(postgres.ConnectionString)
        {
            Database = new NpgsqlConnectionStringBuilder(database.RuntimeConnectionString).Database,
        }.ConnectionString);
        await using (connection.ConfigureAwait(true))
        {
            await connection.OpenAsync(_ct).ConfigureAwait(true);
            var command = create(connection);
            await using (command.ConfigureAwait(true))
            {
                return await command.ExecuteScalarAsync(_ct).ConfigureAwait(true);
            }
        }
    }

    // Completes idle when a claim of queue default finds nothing, and claimed when one finds a job.
    private sealed class ProbedStore(IJobStore inner, TaskCompletionSource idle, TaskCompletionSource claimed) : IJobStore
    {
        public bool TryAdd(StoredJob job) => inner.TryAdd(job);

        public async ValueTask<IReadOnlyList<StoredJob>> ClaimAsync(JobClaim claim, CancellationToken ct)
        {
            var jobs = await inner.ClaimAsync(claim, ct).ConfigureAwait(false);
            if (claim.Queue == "default")
            {
                (jobs.Count == 0 ? idle : claimed).TrySetResult();
            }

            return jobs;
        }

        public bool Complete(StoredJob job) => inner.Complete(job);

        public ValueTask<bool> CompleteAsync(StoredJob job, CancellationToken ct) => inner.CompleteAsync(job, ct);

        public ValueTask<bool> RecordFailureAsync(StoredJob job, JobStatus status, int attempts, DateTimeOffset notBefore, string lastError,
                                                  CancellationToken ct)
            => inner.RecordFailureAsync(job, status, attempts, notBefore, lastError, ct);

        public ValueTask<bool> RescheduleAsync(StoredJob job, DateTimeOffset notBefore, CancellationToken ct)
            => inner.RescheduleAsync(job, notBefore, ct);

        public ValueTask ExtendClaimsAsync(IReadOnlyCollection<StoredJob> jobs, TimeSpan duration, CancellationToken ct)
            => inner.ExtendClaimsAsync(jobs, duration, ct);

        public ValueTask ReleaseClaimsAsync(IReadOnlyCollection<StoredJob> jobs, CancellationToken ct) => inner.ReleaseClaimsAsync(jobs, ct);

        public ValueTask<JobBacklog> MeasureAsync(string queue, CancellationToken ct) => inner.MeasureAsync(queue, ct);

        public ValueTask<int> PurgeAsync(DateTimeOffset before, CancellationToken ct) => inner.PurgeAsync(before, ct);
    }

    // A second context that implements IJobsDbContext; it opens no connection.
    private sealed class OtherJobsContext(DbContextOptions<OtherJobsContext> options, IYafDbContextServices services)
        : YafDbContext(options, services), IJobsDbContext
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.ApplyYafModel(this);
    }

    // Counts the notifications sent through IJobSignal.
    private sealed class CountingSignal : IJobSignal
    {
        private int _count;

        public int Count => Volatile.Read(ref _count);

        public void Notify() => Interlocked.Increment(ref _count);
    }
}
