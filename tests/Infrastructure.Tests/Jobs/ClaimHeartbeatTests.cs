using System.Collections.Concurrent;
using Infrastructure.Tests.Jobs.Fixtures;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using YAF.Application;
using YAF.Application.Errors;
using YAF.Application.Jobs;
using YAF.Application.Pipeline;
using YAF.Application.Registration;
using YAF.Application.Telemetry;
using YAF.Application.UnitOfWork;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Infrastructure.Health;
using YAF.Infrastructure.Jobs;
using YAF.Infrastructure.Jobs.Cron;
using YAF.Testing;

namespace Infrastructure.Tests.Jobs;

// 07 §1.1 (the claim is extended while the handler runs; a runner that lost its claim changes nothing); plan 0032, "Claims", deviation 11 and
// T66. The clock is the test's: the claim's duration is 1 minute, so the heartbeat beats each time the clock has moved 20 s. A handler's job
// names what it does once the test lets its run go on.
public sealed class ClaimHeartbeatTests : IDisposable
{
    private static readonly TimeSpan s_claimDuration = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan s_beat = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan s_poll = TimeSpan.FromSeconds(2);

    private readonly TestClock _clock = new(new DateTimeOffset(2026, 12, 16, 9, 0, 0, TimeSpan.Zero));
    private readonly ConcurrentQueue<Run> _runs = new();
    private readonly InMemoryJobStore _rows;
    private readonly ExtendingStore _store;
    private IHost? _host;

    public ClaimHeartbeatTests()
    {
        _rows = new InMemoryJobStore(_clock.TimeProvider);
        _store = new ExtendingStore(_rows);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _host?.Dispose();

    [Fact]
    public async Task LongHandler_KeepsItsClaim()
    {
        var job = Add("ok");
        await StartAsync();
        await UntilAsync(() => _runs.Count == 1);

        for (var beat = 0; beat < 6; beat++)
        {
            await BeatAsync(job);
        }

        _runs.Single().GoOn.SetResult();
        await UntilAsync(() => Stored(job).Status == JobStatus.Succeeded);
        (Stored(job).Job.ClaimNumber, Stored(job).Job.Attempts, _runs.Count).Should().Be((1, 0, 1));
    }

    [Fact]
    public async Task Heartbeat_ExtendsOnlyTheClaimsOfRunningHandlers()
    {
        var ended = Add("ok");
        var running = Add("ok");
        var next = Add("ok");
        await StartAsync();
        await UntilAsync(() => _runs.Count == 2);
        var others = Add("ok", queue: "elsewhere");
        await _rows.ClaimAsync(new JobClaim("job-runner:elsewhere:other", "elsewhere", 1, s_claimDuration), Ct);
        var claimedUntil = Stored(others).ClaimedUntil;

        // The next job starts once the slot of the ended one is free.
        _runs.Single(run => run.Context.JobId == ended.Id).GoOn.SetResult();
        await UntilAsync(() => _runs.Count == 3);
        await BeatAsync(next);

        Stored(others).ClaimedUntil.Should().Be(claimedUntil);
        _store.Extended.Should().ContainSingle().Which.Should().BeEquivalentTo([running.Id, next.Id]);
    }

    // The exception's message holds a value (12 §2 rule 3), so only its type is logged.
    [Fact]
    public async Task Heartbeat_ThatCannotReachTheStore_IsLoggedByTypeAndTriedAgain()
    {
        var job = Add("ok");
        _store.Extending = Unreachable;
        await StartAsync();
        await UntilAsync(() => _runs.Count == 1);

        _clock.Advance(s_beat);
        await UntilAsync(() => RunnerFailures().Count == 1);
        _store.Extending = null;
        await BeatAsync(job);

        var record = RunnerFailures().Should().ContainSingle().Subject;
        (record.Level, record.GetStructuredStateValue("ExceptionType")).Should().Be((LogLevel.Error, typeof(InvalidOperationException).ToString()));
        (record.Exception, record.Message.Contains("attendee-0001", StringComparison.Ordinal)).Should().Be(((Exception?)null, false));
    }

    [Theory]
    [InlineData("ok", true, "success")]
    [InlineData("ok", false, "success")]
    [InlineData("retry", true, "retry")]
    [InlineData("fail", true, "core.concurrency.conflict")]
    public async Task LostClaim_IsLoggedAndItsOutcomeIsDropped(string action, bool tenant, string outcome)
    {
        var job = Add(action, tenant: tenant);
        await StartAsync(maxConcurrency: 1);
        await ExpireAsync();
        await _rows.ClaimAsync(new JobClaim("job-runner:default:other", "default", 1, s_claimDuration), Ct);

        _runs.Single().GoOn.SetResult();
        await UntilAsync(() => Lost(job).Count > 0);

        var stored = Stored(job);
        (stored.Status, stored.Job.ClaimedBy, stored.LastError).Should().Be((JobStatus.Running, "job-runner:default:other", (string?)null));
        var record = Lost(job).Should().ContainSingle().Subject;
        (record.Level, record.GetStructuredStateValue("Outcome")).Should().Be((LogLevel.Warning, outcome));
        Logs().Should().NotContain(r => r.Id.Id == TelemetryCatalog.JobFailed);
    }

    [Fact]
    public async Task RunnerWhoseOwnClaimExpired_DoesNotStartTheJobItStillRuns()
    {
        var job = Add("ok");
        await StartAsync();
        await ExpireAsync();

        // The runner's poll takes the expired row back, finds that it still runs the job and keeps the new claim until that run ends.
        await UntilAsync(() => Stored(job) is { Status: JobStatus.Running, Job.ClaimNumber: 2 });
        var claims = _store.Claims;
        var due = _host!.Services.GetServices<IHostedService>().OfType<JobRunner>().Single().RunDueAsync(Ct);
        await UntilAsync(() => _store.Claims > claims);
        var runsWhileTheFirstRan = _runs.Count;
        _runs.Single().GoOn.SetResult();
        await UntilAsync(() => _runs.Count == 2);
        _runs.Last().GoOn.SetResult();
        var ended = await due.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        // The dropped run has ended too; taking the expired claim back counted one attempt, and the releases none.
        (runsWhileTheFirstRan, ended, _runs.Last().Context.Attempt).Should().Be((1, 2, 2));
        Stored(job).Status.Should().Be(JobStatus.Succeeded);
        Lost(job).Should().ContainSingle();
    }

    // Both claims have the same holder, so only the claim number tells the late run from the new claim.
    [Fact]
    public async Task LateRunOfTheSameRunner_CannotSettleTheNewClaim()
    {
        var job = Add("ok");
        await StartAsync(maxConcurrency: 1);
        await ExpireAsync();
        var holder = Stored(job).Job.ClaimedBy!;
        await _rows.ClaimAsync(new JobClaim(holder, "default", 1, s_claimDuration), Ct);

        _runs.Single().GoOn.SetResult();
        await UntilAsync(() => Lost(job).Count > 0);

        (Stored(job).Status, Stored(job).Job.ClaimedBy, Stored(job).Job.ClaimNumber).Should().Be((JobStatus.Running, holder, 2));
    }

    // #1759 F1 (plan 0034, T15): the new claim of a job whose earlier run goes on is kept, so it does not lead the queue at each poll.
    [Fact]
    public async Task LostRunThatGoesOn_DoesNotKeepAnotherDueJobWaiting()
    {
        var lost = Add("ok");
        await StartAsync();
        await ExpireAsync();
        await UntilAsync(() => Stored(lost).Job.ClaimNumber == 2);
        var due = Add("ok");

        // Once B is claimed, every slot is taken and the runner claims no more, so a poll is moved only while B waits.
        for (var poll = 0; poll < 2 && Stored(due).Status == JobStatus.Pending; poll++)
        {
            await PollAsync(() => Stored(due).Status != JobStatus.Pending);
        }

        await UntilAsync(() => _runs.Any(run => run.Context.JobId == due.Id));
        (_runs.Count, Stored(lost).Job.ClaimNumber).Should().Be((2, 2));
    }

    // The heartbeat extends the kept claim, and the runner releases it once the earlier run has ended; that run's outcome is dropped. The new run
    // is claim 3 at attempt 2: a claim taken from the released, pending row, not from an expired one, which would count another attempt.
    [Fact]
    public async Task ReleaseWhenTheEarlierRunEnds_MakesTheJobClaimableAgain()
    {
        var job = Add("ok");
        await StartAsync();
        await ExpireAsync();
        await UntilAsync(() => Stored(job) is { Status: JobStatus.Running, Job.ClaimNumber: 2 });
        _store.Extending = null;
        await BeatAsync(job);

        // A cycle of the runner that was under way may claim the released row before the test sees it pending; else the next poll does.
        _runs.Single().GoOn.SetResult();
        await UntilAsync(() => Stored(job).Job.ClaimedBy is null || _runs.Count == 2);
        if (_runs.Count == 1)
        {
            await PollAsync();
        }

        await UntilAsync(() => _runs.Count == 2);
        _runs.Last().GoOn.SetResult();

        await UntilAsync(() => Stored(job).Status == JobStatus.Succeeded);
        (Stored(job).Job.ClaimNumber, _runs.Last().Context.Attempt).Should().Be((3, 2));
        Lost(job).Should().ContainSingle();
    }

    // The owner's decision on #1858 (2026-12-17): the heartbeat extends the kept claim, so a run that goes on past Jobs:ClaimDuration does not
    // have its row taken over at each expiry, each taking one attempt, until the job is parked unrun while that run goes on.
    [Fact]
    public async Task KeptClaimWhileTheEarlierRunGoesOnPastItsDuration_IsNotTakenOverAndNotParked()
    {
        var job = Add("ok");
        await StartAsync();
        await ExpireAsync();
        await UntilAsync(() => Stored(job) is { Status: JobStatus.Running, Job.ClaimNumber: 2 });
        _store.Extending = null;

        // Twelve beats are four claim durations; each also passes a poll, which claims.
        for (var beat = 0; beat < 12; beat++)
        {
            var (extended, claims) = (_store.Extended.Count, _store.Claims);
            _clock.Advance(s_beat);
            await UntilAsync(() => _store.Extended.Count > extended && _store.Claims > claims);
        }

        (Stored(job).Status, Stored(job).Job.ClaimNumber, Stored(job).Job.Attempts).Should().Be((JobStatus.Running, 2, 1));
    }

    [Fact]
    public async Task Stop_WhileTheHeartbeatWaitsForTheStore_ReleasesTheClaim()
    {
        var job = Add("ok");
        var extending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _store.Extending = ct =>
        {
            extending.TrySetResult();
            return Task.Delay(Timeout.InfiniteTimeSpan, ct);
        };
        await StartAsync();
        await UntilAsync(() => _runs.Count == 1);
        _clock.Advance(s_beat);
        await extending.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        using var shutdownTimeout = new CancellationTokenSource();
        var stop = _host!.StopAsync(shutdownTimeout.Token);
        await shutdownTimeout.CancelAsync();
        await stop.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        (Stored(job).Status, Stored(job).Job.ClaimedBy).Should().Be((JobStatus.Pending, (string?)null));
    }

    private static Task Unreachable(CancellationToken ct) => throw new InvalidOperationException("attendee-0001@example.test");

    // Moves the clock to the next beat and waits until the job's claim holds for its duration from now.
    private async Task BeatAsync(StoredJob job)
    {
        _clock.Advance(s_beat);
        await UntilAsync(() => Stored(job).ClaimedUntil == _clock.Now + s_claimDuration).ConfigureAwait(false);
    }

    // The heartbeat cannot reach the store until the claim of the one running job has expired.
    private async Task ExpireAsync()
    {
        await UntilAsync(() => _runs.Count == 1).ConfigureAwait(false);
        _store.Extending = Unreachable;
        _clock.Advance(s_claimDuration + s_poll);
    }

    // Moves the clock by one poll interval and waits until the runner of default has claimed again, so has set its next poll, or until the
    // given condition holds.
    private async Task PollAsync(Func<bool>? done = null)
    {
        var claims = _store.Claims;
        _clock.Advance(s_poll);
        await UntilAsync(() => _store.Claims > claims || done?.Invoke() == true).ConfigureAwait(false);
    }

    private InMemoryJobStore.Row Stored(StoredJob job) => _rows.Rows.Single(row => row.Job.Id == job.Id);

    private IReadOnlyList<FakeLogRecord> Logs() => _host!.Services.GetFakeLogCollector().GetSnapshot();

    private List<FakeLogRecord> RunnerFailures() => [.. Logs().Where(record => record.Id.Id == TelemetryCatalog.JobRunnerFailed)];

    private List<FakeLogRecord> Lost(StoredJob job) =>
        [.. RunnerFailures().Where(record => record.GetStructuredStateValue("JobId") == job.Id.ToString())];

    // Waits until the condition holds; the store changes from the runner's tasks.
    private static async Task UntilAsync(Func<bool> condition)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        limit.CancelAfter(TimeSpan.FromSeconds(10));
        while (!condition())
        {
            await Task.Yield();
            limit.Token.ThrowIfCancellationRequested();
        }
    }

    // A due row of the probe job whose action says how the handler ends; ids increase, so rows are claimed in the order added.
    private StoredJob Add(string action, bool tenant = true, string queue = "default")
    {
        _clock.Advance(TimeSpan.FromMilliseconds(1));
        var row = new StoredJob(JobId.From(Guid.CreateVersion7(_clock.Now)), tenant ? TenantId.From(Guid.CreateVersion7(_clock.Now)) : null,
            "tests.probe", queue, new JobPayloadSerializer().Write(new Probe(action), "tests.probe"), CorrelationId.New(), 3, _clock.Now);
        _rows.TryAdd(row);
        return row;
    }

    private async Task StartAsync(int maxConcurrency = 2)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Production });
        builder.Logging.AddFakeLogging();
        builder.Services.AddSingleton(_clock.TimeProvider).AddSingleton<IHeartbeatRegistry>(new HeartbeatRegistry(_clock.TimeProvider))
            .AddScoped<IUnitOfWork>(_ => new FakeUnitOfWork())
            .AddSingleton<IJobStore>(_store)
            .AddSingleton<ICronOccurrenceStore>(new InMemoryCronOccurrenceStore(_clock.TimeProvider))
            .AddSingleton(JobHandlerRegistration.Create<Probe, HeldProbe<Probe>>())
            .AddScoped(_ => new HeldProbe<Probe>(_runs))
            .AddYafApplication(application => application.UsePipeline(pipeline => pipeline.UseDefaults()));
        builder.AddYafJobs(_ => { });
        builder.Services.Configure<JobsOptions>(options => options.Queues["default"].MaxConcurrency = maxConcurrency);
        _host = builder.Build();
        await _host.StartAsync(Ct).ConfigureAwait(false);
    }

    // One run of a handler, which ends once the test lets it go on.
    private sealed record Run(JobContext Context)
    {
        public TaskCompletionSource GoOn { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    // The in-memory store, whose extension of claims first does what the test says; it records the jobs of each extension and counts the
    // claims of queue default.
    private sealed class ExtendingStore(InMemoryJobStore inner) : IJobStore
    {
        private int _claims;

        public Func<CancellationToken, Task>? Extending { get; set; }

        public ConcurrentQueue<IReadOnlyList<JobId>> Extended { get; } = new();

        public int Claims => Volatile.Read(ref _claims);

        public bool TryAdd(StoredJob job) => inner.TryAdd(job);

        public async ValueTask<IReadOnlyList<StoredJob>> ClaimAsync(JobClaim claim, CancellationToken ct)
        {
            var batch = await inner.ClaimAsync(claim, ct).ConfigureAwait(false);
            if (claim.Queue == "default")
            {
                Interlocked.Increment(ref _claims);
            }

            return batch;
        }

        public bool Complete(StoredJob job) => inner.Complete(job);

        public ValueTask<bool> CompleteAsync(StoredJob job, CancellationToken ct) => inner.CompleteAsync(job, ct);

        public ValueTask<bool> RecordFailureAsync(StoredJob job, JobStatus status, int attempts, DateTimeOffset notBefore, string lastError,
                                                  CancellationToken ct) =>
            inner.RecordFailureAsync(job, status, attempts, notBefore, lastError, ct);

        public ValueTask<bool> RescheduleAsync(StoredJob job, DateTimeOffset notBefore, CancellationToken ct) => inner.RescheduleAsync(job, notBefore, ct);

        public async ValueTask ExtendClaimsAsync(IReadOnlyCollection<StoredJob> jobs, TimeSpan duration, CancellationToken ct)
        {
            await (Extending?.Invoke(ct) ?? Task.CompletedTask).ConfigureAwait(false);
            Extended.Enqueue([.. jobs.Select(job => job.Id)]);
            await inner.ExtendClaimsAsync(jobs, duration, ct).ConfigureAwait(false);
        }

        public ValueTask ReleaseClaimsAsync(IReadOnlyCollection<StoredJob> jobs, CancellationToken ct) => inner.ReleaseClaimsAsync(jobs, ct);

        public ValueTask<JobBacklog> MeasureAsync(string queue, CancellationToken ct) => inner.MeasureAsync(queue, ct);

        public ValueTask<int> PurgeAsync(DateTimeOffset before, CancellationToken ct) => inner.PurgeAsync(before, ct);
    }

    // Generic, so that the generated registry of this assembly does not list it. Its limit is longer than any test moves the clock.
    [Timeout(3600)]
    private sealed class HeldProbe<TJob>(ConcurrentQueue<Run> runs) : IJobHandler<TJob>
        where TJob : IJob
    {
        public async ValueTask<Result> HandleAsync(TJob job, JobContext context, CancellationToken ct)
        {
            var run = new Run(context);
            runs.Enqueue(run);
            await run.GoOn.Task.WaitAsync(ct).ConfigureAwait(false);
            return ((Probe)(object)job).Action switch
            {
                "fail" => Result.Failure(ApplicationErrors.ConcurrencyConflict.ToError()),
                "retry" => JobErrors.Retry(TimeSpan.FromMinutes(5)),
                _ => Result.Success(),
            };
        }
    }
}
