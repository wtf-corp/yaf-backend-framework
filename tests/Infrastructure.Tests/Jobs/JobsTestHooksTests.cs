using System.Collections.Concurrent;
using Infrastructure.Tests.Jobs.Fixtures;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using YAF.Application;
using YAF.Application.Jobs;
using YAF.Application.Pipeline;
using YAF.Application.Registration;
using YAF.Application.Scheduling;
using YAF.Application.UnitOfWork;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Infrastructure.Health;
using YAF.Infrastructure.Jobs;
using YAF.Infrastructure.Jobs.Cron;
using YAF.Testing;

namespace Infrastructure.Tests.Jobs;

// 15 §3.2 (factory.Jobs.RunDueAsync, factory.Cron.TriggerAsync; amendment of 2026-12-15); plan 0032, T37. The clock is the test's: while
// it stands still, the idle runners of the started host claim only when a commit or the hook makes them.
public sealed class JobsTestHooksTests : IDisposable
{
    private const string Sweep = "tests.sweep";

    private static readonly TenantId s_tenant = TenantId.From(Guid.Parse("0193b2c4-0000-7000-8000-000000000001"));

    private readonly TestClock _clock = new(new DateTimeOffset(2026, 12, 16, 9, 0, 0, TimeSpan.Zero));
    private readonly Runs _runs = new();
    private readonly InMemoryJobStore _store;
    private IHost? _host;

    public JobsTestHooksTests() => _store = new InMemoryJobStore(_clock.TimeProvider);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _host?.Dispose();

    [Fact]
    public async Task RunDue_RunsEveryDueJobOfEveryQueueAndReturnsTheirCount()
    {
        var hooks = await StartAsync();

        // More jobs of default than its MaxConcurrency of 4.
        string[] ofDefault = ["a", "b", "c", "d", "e", "f"];
        Array.ForEach(ofDefault, name => Add(name));
        Add("g", "maintenance");
        Add("h", "reports");

        var count = await hooks.RunDueAsync(Ct);

        count.Should().Be(8);
        _runs.Names.Should().BeEquivalentTo([.. ofDefault, "g", "h"]);
        _store.Rows.Should().OnlyContain(row => row.Status == JobStatus.Succeeded);
    }

    [Fact]
    public async Task RunDue_RunsTheJobsThatThoseJobsSchedule()
    {
        var hooks = await StartAsync();
        Add("then:then:last");

        var count = await hooks.RunDueAsync(Ct);

        count.Should().Be(3);
        _runs.Names.Should().Equal("then:then:last", "then:last", "last");
    }

    [Fact]
    public async Task RunDue_LeavesAJobThatIsNotDue()
    {
        var hooks = await StartAsync();
        Add("later", notBefore: _clock.Now.AddMinutes(5));

        var count = await hooks.RunDueAsync(Ct);
        var whileNotDue = _runs.Names;
        _clock.Advance(TimeSpan.FromMinutes(5));
        await hooks.RunDueAsync(Ct);

        (count, whileNotDue.Count).Should().Be((0, 0));
        _runs.Names.Should().Equal("later");
    }

    // The host's runner has claimed the job and runs it; the hook returns once that run has ended, and does not run the job again.
    [Fact]
    public async Task RunDue_WhileTheHostsRunnerRunsAJob_WaitsForIt()
    {
        Add("wait");
        var hooks = Hooks();
        await _host!.StartAsync(Ct);
        await _runs.Waiting.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        var run = hooks.RunDueAsync(Ct);
        var endedWhileTheJobRan = run.IsCompleted;
        _runs.Release.SetResult();
        var count = await run.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        (endedWhileTheJobRan, count).Should().Be((false, 1));
        _runs.Names.Should().Equal("wait");
        _store.Rows.Should().OnlyContain(row => row.Status == JobStatus.Succeeded);
    }

    [Fact]
    public async Task RunDue_OfAHostThatIsNotStarted_Throws()
    {
        var runDue = () => Hooks().RunDueAsync(Ct);

        (await runDue.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().Contain("start the host");
    }

    // Twice at one instant of the clock: each call runs the cron job, with the jobs it schedules.
    [Fact]
    public async Task Trigger_RunsTheNamedCronJobNow()
    {
        var hooks = await StartAsync();

        await hooks.TriggerAsync(Sweep, Ct);
        var first = _runs.Names;
        await hooks.TriggerAsync(Sweep, Ct);

        first.Should().Equal(Sweep, "swept");
        _runs.Names.Should().Equal(Sweep, "swept", Sweep, "swept");
        _store.Rows.Should().OnlyContain(row => row.Status == JobStatus.Succeeded);
    }

    [Fact]
    public async Task Trigger_OfAnUnknownName_Throws()
    {
        var hooks = await StartAsync();

        var trigger = () => hooks.TriggerAsync("tests.unknown", Ct);

        (await trigger.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().Contain("tests.unknown");
        _store.Rows.Should().BeEmpty();
    }

    [Fact]
    public async Task Hooks_ThrowInProduction()
    {
        Add("a");
        var hooks = Hooks(Environments.Production);

        var runDue = () => hooks.RunDueAsync(Ct);
        var trigger = () => hooks.TriggerAsync(Sweep, Ct);

        (await runDue.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().Contain("Production");
        (await trigger.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().Contain("Production");
        _runs.Names.Should().BeEmpty();
    }

    private void Add(string action, string queue = "default", DateTimeOffset? notBefore = null) => _store.TryAdd(new StoredJob(
        JobId.From(Guid.CreateVersion7(_clock.Now)), s_tenant, "tests.probe", queue,
        new JobPayloadSerializer().Write(new Probe(action), "tests.probe"), CorrelationId.New(), 3, notBefore ?? _clock.Now));

    // Starts the host; the first call ends once each runner has made its first claim, so what a test then adds waits for the hook.
    private async Task<JobsTestHooks> StartAsync()
    {
        var hooks = Hooks();
        await _host!.StartAsync(Ct).ConfigureAwait(false);
        await hooks.RunDueAsync(Ct).ConfigureAwait(false);
        return hooks;
    }

    // Builds a host with the probe job, the cron job and the further queue reports, and gives its hooks.
    private JobsTestHooks Hooks(string? environment = null)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = environment ?? Environments.Development });
        builder.Services.AddLogging().AddMetrics().AddSingleton(_clock.TimeProvider)
            .AddSingleton<IHeartbeatRegistry>(new HeartbeatRegistry(_clock.TimeProvider))
            .AddScoped<IUnitOfWork>(_ => new FakeUnitOfWork())
            .AddSingleton<IJobStore>(_store)
            .AddSingleton<ICronOccurrenceStore>(new OccurrencesOver(_store, _clock.TimeProvider))
            .AddSingleton(JobHandlerRegistration.Create<Probe, HookProbe<Probe>>())
            .AddScoped(provider => new HookProbe<Probe>(_runs, provider.GetRequiredService<IJobScheduler>()))
            .AddSingleton(CronJobRegistration.Create<SweepCronJob<Probe>>(Sweep, "0 3 * * *"))
            .AddScoped(_ => new SweepCronJob<Probe>(_runs))
            .AddYafApplication(application => application.UsePipeline(pipeline => pipeline.UseDefaults()));
        builder.AddYafJobs(_ => { });
        builder.Services.Configure<JobsOptions>(options => options.Queues["reports"] = new JobQueueOptions());
        _host = builder.Build();
        return _host.Services.GetRequiredService<JobsTestHooks>();
    }

    private sealed class Runs
    {
        private readonly ConcurrentQueue<string> _names = new();

        public IReadOnlyList<string> Names => [.. _names];

        public TaskCompletionSource Waiting { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Add(string name) => _names.Enqueue(name);
    }

    // The occurrence store over the job store, so that a triggered occurrence's job row is one a runner claims, as in the database.
    private sealed class OccurrencesOver(InMemoryJobStore jobs, TimeProvider time) : ICronOccurrenceStore
    {
        private readonly InMemoryCronOccurrenceStore _inner = new(time);

        public ValueTask<DateTimeOffset?> LastAsync(string jobName, CancellationToken ct) => _inner.LastAsync(jobName, ct);

        public async ValueTask<bool> TryTriggerAsync(string jobName, DateTimeOffset scheduledFor, StoredJob job, CancellationToken ct) =>
            await _inner.TryTriggerAsync(jobName, scheduledFor, job, ct).ConfigureAwait(false) && jobs.TryAdd(job);

        public ValueTask RecordSkippedAsync(string jobName, IReadOnlyCollection<DateTimeOffset> scheduledFor, CancellationToken ct) =>
            _inner.RecordSkippedAsync(jobName, scheduledFor, ct);

        public ValueTask<int> PurgeAsync(DateTimeOffset before, CancellationToken ct) => _inner.PurgeAsync(before, ct);
    }

    // Generic, as the cron job below, so that the generated registry of this assembly does not list it. "then:x" schedules the job x, and
    // "wait" runs until the test releases it.
    private sealed class HookProbe<TJob>(Runs runs, IJobScheduler jobs) : IJobHandler<TJob>
        where TJob : IJob
    {
        public async ValueTask<Result> HandleAsync(TJob job, JobContext context, CancellationToken ct)
        {
            var action = ((Probe)(object)job).Action;
            runs.Add(action);
            if (action.StartsWith("then:", StringComparison.Ordinal))
            {
                jobs.Schedule(new Probe(action["then:".Length..]));
            }
            else if (action == "wait")
            {
                runs.Waiting.TrySetResult();
                await runs.Release.Task.WaitAsync(ct).ConfigureAwait(false);
            }

            return Result.Success();
        }
    }

    private sealed class SweepCronJob<TJob>(Runs runs) : ICronJob
        where TJob : IJob
    {
        public async ValueTask<Result> ExecuteAsync(CronContext ctx, CancellationToken ct)
        {
            runs.Add(ctx.Name);
            await ctx.ForEachTenantAsync([s_tenant], (_, jobs, _) =>
            {
                jobs.Schedule(new Probe("swept"));
                return ValueTask.CompletedTask;
            }, ct).ConfigureAwait(false);
            return Result.Success();
        }
    }
}
