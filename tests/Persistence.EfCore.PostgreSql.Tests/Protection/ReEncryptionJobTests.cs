using System.Collections.Concurrent;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using YAF.Application;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Application.Jobs;
using YAF.Application.Registration;
using YAF.Application.Scheduling;
using YAF.Application.Security;
using YAF.Application.Security.Protection;
using YAF.Application.UnitOfWork;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Infrastructure.Jobs;
using YAF.Persistence.EfCore.Jobs;
using YAF.Persistence.EfCore.PostgreSql;
using YAF.Persistence.EfCore.Protection;
using YAF.Testing;
using YAF.Testing.Integration;
using static Persistence.EfCore.PostgreSql.Tests.Protection.RepositoryProtectionTests;

namespace Persistence.EfCore.PostgreSql.Tests.Protection;

// The cron job yaf.reencrypt and the job it schedules (05 §6; 07 §3; plan 0032, Q7, T56), on the job store and the tables of CourseJobs. An
// occurrence runs on a host that is built and never started, as the system principal without a tenant and in a unit of work, as the runner of
// queue cron runs it; the scheduled job is run by the runners of a second, started host on the same database.
[Collection(YafCollections.Global)]
[Trait("Category", "Docker")]
public sealed class ReEncryptionJobTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private const string Name = "yaf.reencrypt";
    private const string Sentinel = "tests.sentinel";
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(30);

    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TestClock _clock = new();
    private readonly RecordedEvents _events = new();
    private KeyValuePair<string, string?>[] _keys = Instance<CourseContext>.NewRingKeys();
    private YafTestDatabase? _database;

    [Fact]
    public async Task CronJob_SchedulesOneJobOfQueueMaintenance()
    {
        using var host = await ScheduleOnlyHostAsync();

        var result = await RunOccurrenceAsync(host);

        result.ShouldSucceed();
        CronJob(host).DefaultSchedule.Should().Be("0 30 2 * * *");
        (await RowsAsync()).Should().ContainSingle().Which.Should().BeEquivalentTo(new
        {
            Name, Queue = "maintenance", Tenant = (Guid?)null, DeduplicationKey = Name, Status = "pending", Payload = "{}",

            // Its own, so that a Yaf:Pipeline:DefaultTimeout never cancels a long pass.
            Timeout = (TimeSpan?)TimeSpan.FromDays(1),
        });
        _events.Types.Should().Equal(SecurityEventTypes.ElevationStarted, SecurityEventTypes.ElevationEnded);
    }

    [Fact]
    public async Task SecondOccurrenceWhileOneIsPendingOrRunning_SchedulesNone()
    {
        using var host = await ScheduleOnlyHostAsync();
        (await RunOccurrenceAsync(host)).ShouldSucceed();

        var whilePending = await RunOccurrenceAsync(host);
        var claimed = await ElevatedAsync(host, services => services.GetRequiredService<IJobStore>()
            .ClaimAsync(new JobClaim("job-runner:maintenance:a", "maintenance", 10, TimeSpan.FromMinutes(1)), _ct).AsTask());
        var whileRunning = await RunOccurrenceAsync(host);

        whilePending.ShouldSucceed();
        whileRunning.ShouldSucceed();
        (await RowsAsync()).Should().ContainSingle().Which.Should().BeEquivalentTo(new { Id = claimed.Single().Id.Value, Status = "running" });
    }

    [Fact]
    public async Task JobThatAsksForARetry_ReturnsToPendingUnderItsKey()
    {
        var pass = new FixedPass(remaining: 1);
        using var scheduling = await ScheduleOnlyHostAsync();
        (await RunOccurrenceAsync(scheduling)).ShouldSucceed();
        using var running = await RunningHostAsync(pass);

        await PendingAfterAsync(pass, passes: 1);
        var second = await RunOccurrenceAsync(scheduling);

        second.ShouldSucceed();
        var row = (await RowsAsync()).Should().ContainSingle().Subject;
        row.Should().BeEquivalentTo(new { Status = "pending", DeduplicationKey = Name, Attempts = 0, LastError = (string?)null });
        row.NotBefore.Should().BeAfter(_clock.Now);
        await running.StopAsync(_ct);
    }

    [Fact]
    public async Task JobThatAsksForMoreRetriesThanMaxAttempts_IsNotParked()
    {
        var pass = new FixedPass(remaining: 1);
        using var scheduling = await ScheduleOnlyHostAsync(KeyValuePair.Create<string, string?>("Jobs:MaxAttempts", "2"));
        (await RunOccurrenceAsync(scheduling)).ShouldSucceed();
        using var running = await RunningHostAsync(pass);

        await PendingAfterAsync(pass, passes: 1);
        await AdvanceToNextPassAsync(pass, passes: 2);
        await AdvanceToNextPassAsync(pass, passes: 3);
        await AdvanceToNextPassAsync(pass, passes: 4);

        (await RowsAsync()).Should().ContainSingle().Which.Should().BeEquivalentTo(new { Status = "pending", Attempts = 0, MaxAttempts = 2 });
        await running.StopAsync(_ct);
    }

    [Fact]
    public async Task Job_RewritesValuesUnderAnOldKey()
    {
        using var service = new Instance<CourseContext>(await ConnectionStringAsync(), TenantId.New(), _keys, _clock.TimeProvider);
        await service.SaveAsync((db, tracker) => new LearnerRepository(db, tracker).AddAsync(NewLearner(1), _ct).AsTask(), _ct);
        _keys =
        [
            .. _keys.Where(pair => pair.Key != $"Encryption:Current:{KeyPurposes.Encryption}"),
            KeyValuePair.Create<string, string?>($"Encryption:Keys:{KeyPurposes.Encryption}:next", Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))),
            KeyValuePair.Create<string, string?>($"Encryption:Current:{KeyPurposes.Encryption}", "next"),
        ];
        using var scheduling = await ScheduleOnlyHostAsync();
        (await RunOccurrenceAsync(scheduling)).ShouldSucceed();

        using var running = await RunningHostAsync();
        await Eventually.Async(async () => (await RowsAsync().ConfigureAwait(true)).Single().Status.Should().Be("succeeded"), s_timeout, _ct);

        (await service.ReadAsync((db, _) => db.Database.SqlQuery<string>($"SELECT recovery_code_protected AS \"Value\" FROM learners").SingleAsync(_ct)))
            .Should().StartWith("yaf1:next:");
        await running.StopAsync(_ct);
    }

    [Fact]
    public async Task Job_WithRowsLeft_AsksForARetry()
    {
        using var host = await ScheduleOnlyHostAsync();
        using var scope = host.Services.CreateScope();
        var context = new JobContext(JobId.New(), Name, "maintenance", 1);
        var handler = host.Services.GetServices<JobHandlerRegistration>().Single();

        var left = await new ReEncryptionJobHandler(new FixedPass(remaining: 3)).HandleAsync(new ReEncryptionJob(), context, _ct);
        var none = await handler.InvokeAsync(scope.ServiceProvider, new ReEncryptionJob(), context, _ct);

        left.Errors.Should().ContainSingle().Which.Code.Should().Be(JobErrors.Retry(TimeSpan.Zero).Code);
        none.ShouldSucceed();
    }

    [Fact]
    public async Task HostWithEncryptionAndWithoutJobs_StillStarts()
    {
        using var host = await BuildAsync(jobs: false);

        var start = () => host.StartAsync(_ct);

        await start.Should().NotThrowAsync();
        CronJob(host).Name.Should().Be(Name);
        await host.StopAsync(_ct);
    }

    [Fact]
    public async Task WithoutConfiguration_IsTriggeredOnItsDefaultSchedule()
    {
        (await OccurrencesOfADayAsync()).Should().BeEquivalentTo(Name, Sentinel);
    }

    [Fact]
    public async Task DisabledInConfiguration_IsNotTriggered()
    {
        (await OccurrencesOfADayAsync(KeyValuePair.Create<string, string?>($"Cron:Jobs:{Name}:Enabled", "false"))).Should().Equal(Sentinel);
    }

    private static CronJobRegistration CronJob(IHost host) => host.Services.GetServices<CronJobRegistration>().Single(job => job.Name == Name);

    // The cron jobs with a triggered occurrence once the sentinel has one: a second cron job on the schedule of yaf.reencrypt, which the
    // trigger looks at after it on the same tick. The host's other cron jobs are off, or they could be in the list too: the audit feature's hourly
    // yaf.audit.verify, and yaf.jobs.purge of 03:15, which the clock can pass before the sentinel is read.
    private async Task<List<string>> OccurrencesOfADayAsync(params KeyValuePair<string, string?>[] settings)
    {
        using var host = await BuildAsync(
            settings:
            [
                .. settings,
                KeyValuePair.Create<string, string?>("Cron:CatchUpWindow", "1.00:00:00"),
                KeyValuePair.Create<string, string?>("Cron:Jobs:yaf.audit.verify:Enabled", "false"),
                KeyValuePair.Create<string, string?>("Cron:Jobs:yaf.jobs.purge:Enabled", "false"),
            ],
            configure: services => services
                .AddSingleton(CronJobRegistration.Create<ReEncryptionCron>(Sentinel, "0 30 2 * * *"))
                .Replace(ServiceDescriptor.Singleton<IReEncryption>(new FixedPass(remaining: 0)))).ConfigureAwait(true);
        await host.StartAsync(_ct).ConfigureAwait(true);
        List<string> triggered = [];
        await Eventually.Async(
            async () =>
            {
                _clock.Advance(TimeSpan.FromMinutes(30));
                triggered = await ElevatedAsync(services => services.GetRequiredService<CourseContext>().Set<CronOccurrenceRow>().AsNoTracking()
                    .Where(row => row.Status == "triggered").Select(row => row.JobName).Distinct().ToListAsync(_ct)).ConfigureAwait(true);
                triggered.Should().Contain(Sentinel);
            },
            s_timeout,
            _ct).ConfigureAwait(true);
        await host.StopAsync(_ct).ConfigureAwait(true);
        return triggered;
    }

    private async Task AdvanceToNextPassAsync(FixedPass pass, int passes)
    {
        _clock.Advance((await RowsAsync().ConfigureAwait(true)).Single().NotBefore - _clock.Now);
        await PendingAfterAsync(pass, passes).ConfigureAwait(true);
    }

    // Waits until the job has run the passes and waits for the next one, so that the clock never moves while it is claimed.
    private Task PendingAfterAsync(FixedPass pass, int passes) => Eventually.Async(
        async () =>
        {
            pass.Runs.Should().Be(passes);
            var row = (await RowsAsync().ConfigureAwait(true)).Single();
            row.Status.Should().Be("pending");
            row.NotBefore.Should().BeAfter(_clock.Now);
        },
        s_timeout,
        _ct);

    // Runs one occurrence of yaf.reencrypt in a scope and a unit of work of its own.
    private async Task<Result> RunOccurrenceAsync(IHost host)
    {
        using var scope = host.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IUnitOfWork>()
            .ExecuteAsync(token => CronJob(host).InvokeAsync(scope.ServiceProvider, new Occurrence(_clock.Now), token), _ct).ConfigureAwait(true);
    }

    private Task<List<JobRow>> RowsAsync() => ElevatedAsync(services => services.GetRequiredService<CourseContext>().Set<JobRow>()
        .AsNoTracking().Where(row => row.Queue != "cron").ToListAsync(_ct));

    private async Task<T> ElevatedAsync<T>(Func<IServiceProvider, Task<T>> work)
    {
        using var host = await ScheduleOnlyHostAsync().ConfigureAwait(true);
        return await ElevatedAsync(host, work).ConfigureAwait(true);
    }

    private async Task<T> ElevatedAsync<T>(IHost host, Func<IServiceProvider, Task<T>> work)
    {
        using var scope = host.Services.CreateScope();
        var elevation = await scope.ServiceProvider.GetRequiredService<ITenantElevation>().CrossTenantAsync("re-encryption job tests", _ct).ConfigureAwait(true);
        await using (elevation.ConfigureAwait(true))
        {
            return await work(scope.ServiceProvider).ConfigureAwait(true);
        }
    }

    // A host that is never started, whose every scope is the system principal's without a tenant.
    private Task<IHost> ScheduleOnlyHostAsync(params KeyValuePair<string, string?>[] settings) => BuildAsync(
        settings: settings,
        configure: services => services.AddSingleton<IExecutionContextAccessor>(FakeExecutionContext.ForSystem($"cron:{Name}", TenantId.New()).WithoutTenant()));

    // A started host, whose runners run the jobs, with the pass in place of the real re-encryption when one is given.
    private async Task<IHost> RunningHostAsync(FixedPass? pass = null)
    {
        var host = await BuildAsync(configure: services =>
        {
            if (pass is not null)
            {
                services.Replace(ServiceDescriptor.Singleton<IReEncryption>(pass));
            }
        }).ConfigureAwait(true);
        await host.StartAsync(_ct).ConfigureAwait(true);
        return host;
    }

    private async Task<string> ConnectionStringAsync()
        => (_database ??= await MigratedDatabase.CreateAsync(postgres, $"reencrypt_{Guid.CreateVersion7():N}", _ct).ConfigureAwait(true)).RuntimeConnectionString;

    private async Task<IHost> BuildAsync(bool jobs = true, KeyValuePair<string, string?>[]? settings = null, Action<IServiceCollection>? configure = null)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
        builder.ConfigureContainer(new DefaultServiceProviderFactory(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true }));
        builder.Configuration.AddInMemoryCollection(
            [KeyValuePair.Create<string, string?>("ConnectionStrings:courses", await ConnectionStringAsync().ConfigureAwait(true)), .. _keys, .. settings ?? []]);
        builder.Services.AddSingleton(_clock.TimeProvider);
        builder.Services.AddSingleton<ISecurityEventRecorder>(_events);
        builder.Services.AddYafApplication(_ => { });
        builder.AddYafPostgres<CourseContext>("courses");
        if (jobs)
        {
            builder.AddYafJobs(jobsBuilder => jobsBuilder.UseJobs<CourseContext>());
        }

        configure?.Invoke(builder.Services);
        return builder.Build();
    }

    // A pass of re-encryption that rewrites nothing, leaves the given count and counts its runs.
    private sealed class FixedPass(long remaining) : IReEncryption
    {
        private int _runs;

        public int Runs => Volatile.Read(ref _runs);

        public Task<long> RunAsync(CancellationToken ct)
        {
            Interlocked.Increment(ref _runs);
            return Task.FromResult(remaining);
        }

        public Task<long> CountRemainingAsync(CancellationToken ct) => Task.FromResult(remaining);
    }

    private sealed class RecordedEvents : ISecurityEventRecorder
    {
        private readonly ConcurrentQueue<SecurityEvent> _recorded = new();

        // The types recorded so far with the reason of the cron job's own elevation.
        public IEnumerable<string> Types => _recorded.Where(recorded => recorded.Reason == "schedule re-encryption").Select(recorded => recorded.Type);

        public void Record(SecurityEvent securityEvent) => _recorded.Enqueue(securityEvent);
    }

    private sealed class Occurrence(DateTimeOffset scheduledFor) : CronContext
    {
        public override string Name => ReEncryptionJobTests.Name;

        public override DateTimeOffset ScheduledFor => scheduledFor;

        public override ValueTask ForEachTenantAsync(
            IReadOnlyCollection<TenantId> tenants, Func<TenantId, IJobScheduler, CancellationToken, ValueTask> schedule, CancellationToken ct)
            => throw new NotSupportedException("The cron job fans out to no tenant.");
    }
}
