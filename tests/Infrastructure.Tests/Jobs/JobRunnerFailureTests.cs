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
using YAF.Application.Security;
using YAF.Application.Telemetry;
using YAF.Application.UnitOfWork;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Infrastructure.Health;
using YAF.Infrastructure.Jobs;
using YAF.Infrastructure.Jobs.Cron;
using YAF.Infrastructure.Messaging.Outbox;
using YAF.Testing;

namespace Infrastructure.Tests.Jobs;

// 07 §1.1 (outcomes: failure, backoff, parking, Retry, Abandon; a lost claim is an attempt), §5 item 2; 09 §8 (jobs.parked); plan 0032,
// "Outcomes", "Claims" and T25; plan 0034, T16 (a store that fails while it settles or parks). Time is the test's clock and moves only when a
// test moves it, past the poll interval of 2 s, so each move lets the runner claim once more.
public sealed class JobRunnerFailureTests : IDisposable
{
    private const string Killed = "job-runner:default:killed";
    private static readonly TimeSpan s_poll = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan s_claimDuration = TimeSpan.FromMinutes(1);
    private static readonly TenantId s_tenant = TenantId.From(Guid.Parse("0193b2c4-0000-7000-8000-000000000002"));

    private readonly TestClock _clock = new(new DateTimeOffset(2026, 12, 16, 9, 0, 0, TimeSpan.Zero));
    private readonly ConcurrentQueue<SecurityEvent> _events = new();
    private readonly ConcurrentQueue<JobContext> _runs = new();
    private readonly InMemoryJobStore _store;
    private readonly FaultyStore _faulty;
    private IHost? _host;

    public JobRunnerFailureTests()
    {
        _store = new InMemoryJobStore(_clock.TimeProvider);
        _faulty = new FaultyStore(_store);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _host?.Dispose();

    [Fact]
    public async Task FailedJob_IsRetriedAfterItsBackoff()
    {
        var row = Add("fail");
        await StartAsync();
        var failed = await SettledAsync(row, JobStatus.Pending, runs: 1);
        var settledAt = _clock.Now;

        await NextRunAsync(row, s_poll, runs: 2);

        (failed.Job.Attempts, failed.Job.ClaimedBy).Should().Be((1, (string?)null));
        failed.Job.NotBefore.Should().BeOnOrAfter(settledAt).And.BeOnOrBefore(settledAt + Backoff.Ceiling(1));
        _runs.Select(run => run.Attempt).Should().Equal(1, 2);
    }

    [Fact]
    public async Task AtMaxAttempts_IsParkedWithJobsParked()
    {
        var row = Add("fail", maxAttempts: 1);
        await StartAsync();

        var parked = await SettledAsync(row, JobStatus.Parked, runs: 1);

        await UntilAsync(() => Logs().Any(record => record.Id.Id == TelemetryCatalog.JobParked));
        parked.Job.Attempts.Should().Be(1);
        var parkedEvent = Parked().Should().ContainSingle().Subject;
        (parkedEvent.Type, parkedEvent.Tenant, parkedEvent.Resource, parkedEvent.Reason).Should()
            .Be((SecurityEventTypes.JobsParked, (TenantId?)s_tenant, "tests.probe", ApplicationErrors.ConcurrencyConflict.Code));
        Logs().Should().ContainSingle(record => record.Id.Id == TelemetryCatalog.JobParked).Which.Level.Should().Be(LogLevel.Error);
    }

    [Fact]
    public async Task Retry_SetsNotBeforeToTheGivenDelay()
    {
        var row = Add("retry");
        await StartAsync();

        var retried = await SettledAsync(row, JobStatus.Pending, runs: 1);

        (retried.Job.NotBefore, retried.Job.ClaimedBy).Should().Be((_clock.Now + TimeSpan.FromMinutes(5), (string?)null));
    }

    [Fact]
    public async Task Retry_CountsNoAttemptAndIsNeverParkedHoweverOftenItAsks()
    {
        var row = Add("retry", maxAttempts: 1);
        await StartAsync();

        await RetriedAsync(row, times: 3);

        var stored = await SettledAsync(row, JobStatus.Pending, runs: 3);
        (stored.Job.Attempts, stored.LastError, Parked().Count == 0).Should().Be((0, (string?)null, true));
        _runs.Select(run => run.Attempt).Should().Equal(1, 1, 1);
    }

    [Fact]
    public async Task Abandon_FailsWithoutRetryOrParking()
    {
        var row = Add("abandon");
        await StartAsync();

        var abandoned = await SettledAsync(row, JobStatus.Failed, runs: 1);

        (abandoned.LastError, abandoned.CompletedAt, Parked().Count == 0).Should().Be((JobErrors.Abandon.Code, (DateTimeOffset?)_clock.Now, true));
    }

    [Fact]
    public async Task InvalidPayload_IsParkedAtOnce()
    {
        var row = Add("ok", payload: "{\"action\":\"ok\\u0007\"}");
        await StartAsync();

        var parked = await SettledAsync(row, JobStatus.Parked, runs: 0);

        await UntilAsync(() => Parked().Count == 1);
        (parked.Job.Attempts, parked.LastError).Should().Be((1, "core.input.invalid_characters"));
    }

    [Fact]
    public async Task ExpiredClaimOfAKilledRunner_IsRunByAnother()
    {
        var row = Add("ok");
        await ClaimAndKillAsync(times: 1);
        await StartAsync();

        var ran = await SettledAsync(row, JobStatus.Succeeded, runs: 1);

        (ran.Job.Attempts, ran.Job.ClaimNumber, _runs.Single().Attempt).Should().Be((1, 2, 2));
        ran.Job.ClaimedBy.Should().StartWith("job-runner:default:").And.NotBe(Killed);
    }

    [Fact]
    public async Task JobWithoutATenant_IsCompletedByTheRunner()
    {
        var row = Add("ok", tenant: false);
        await StartAsync();

        var completed = await SettledAsync(row, JobStatus.Succeeded, runs: 1);

        completed.CompletedAt.Should().Be(_clock.Now);
    }

    [Fact]
    public async Task LastError_HoldsTypeAndCodesAndNoMessage()
    {
        var thrown = Add("throw");
        var failed = Add("fail");
        await StartAsync();

        var afterThrow = await SettledAsync(thrown, JobStatus.Pending, runs: 2);
        var afterFailure = await SettledAsync(failed, JobStatus.Pending, runs: 2);

        (afterThrow.LastError, afterFailure.LastError).Should().Be((typeof(InvalidOperationException).ToString(), ApplicationErrors.ConcurrencyConflict.Code));
    }

    // The exception's message holds a value (12 §2 rule 3), so only its type is logged.
    [Fact]
    public async Task ThrowingHandler_IsLoggedByTypeOnly()
    {
        var row = Add("throw");
        await StartAsync();

        await SettledAsync(row, JobStatus.Pending, runs: 1);

        await UntilAsync(() => Logs().Any(r => r.Id.Id == TelemetryCatalog.JobFailed));
        var record = Logs().Should().ContainSingle(r => r.Id.Id == TelemetryCatalog.JobFailed).Subject;
        (record.Level, record.GetStructuredStateValue("Error")).Should().Be((LogLevel.Warning, typeof(InvalidOperationException).ToString()));
        Logs().Should().NotContain(r => r.Message.Contains("attendee-0001", StringComparison.Ordinal) || r.Exception != null);
    }

    [Fact]
    public async Task KeyedJobThatFails_ReturnsToPendingAndASecondScheduleMeanwhileAddedNothing()
    {
        var row = Add("fail", key: "session-1");
        await StartAsync();
        await SettledAsync(row, JobStatus.Pending, runs: 1);

        var added = _store.TryAdd(Row("ok", key: "session-1"));

        (added, _store.Rows.Count).Should().Be((false, 1));
    }

    [Fact]
    public async Task KeyedJobThatAsksForRetry_KeepsItsKey()
    {
        var row = Add("retry", key: "session-1");
        await StartAsync();
        var retried = await SettledAsync(row, JobStatus.Pending, runs: 1);

        var added = _store.TryAdd(Row("ok", key: "session-1"));

        (added, retried.Job.DeduplicationKey).Should().Be((false, "session-1"));
    }

    // Each killed runner's claim expires, and taking it over counts an attempt (deviation 11); at the limit the row is parked unrun.
    [Fact]
    public async Task JobWhoseRunsKeepLosingTheirClaim_IsParkedAtItsLimitWithoutRunningAgain()
    {
        var row = Add("ok", maxAttempts: 2);
        await ClaimAndKillAsync(times: 2);
        await StartAsync();

        var parked = await SettledAsync(row, JobStatus.Parked, runs: 0);

        await UntilAsync(() => Parked().Count == 1);
        (parked.Job.Attempts, parked.Job.ClaimNumber, parked.LastError).Should().Be((2, 3, "claim expired"));
    }

    [Fact]
    public async Task ParkThatThrows_StartsTheRestOfTheBatch()
    {
        var atLimit = Row("ok", maxAttempts: 1) with { Attempts = 1 };
        _store.TryAdd(atLimit);
        var second = Add("ok");
        var third = Add("ok");
        _faulty.Throw(FaultyStore.Park, times: 1);
        await StartAsync();

        await UntilAsync(() => _runs.Count == 2 && Stored(second).Status == JobStatus.Succeeded && Stored(third).Status == JobStatus.Succeeded);

        Stored(atLimit).Status.Should().Be(JobStatus.Running);
        ShouldBeLoggedByTypeOnly();
    }

    [Fact]
    public async Task SettleThatThrows_IsLoggedByTypeAndTheClaimExpires()
    {
        var row = Add("retry");
        _faulty.Throw(FaultyStore.Reschedule, times: 1);
        await StartAsync();
        await Runner().RunDueAsync(Ct);
        ShouldBeLoggedByTypeOnly();
        (Stored(row).Status, _runs.Count).Should().Be((JobStatus.Running, 1));

        _clock.Advance(s_claimDuration + s_poll);
        await Runner().RunDueAsync(Ct);

        var retried = Stored(row);
        (retried.Status, retried.Job.ClaimNumber).Should().Be((JobStatus.Pending, 2));
        _runs.Select(run => run.Attempt).Should().Equal(1, 2);
    }

    // A job without a tenant is completed after its handler's unit of work committed (plan 0032, Q2): a crash between the two, here a
    // completion that does not reach the store, leaves its claim to expire, and the job runs again.
    [Fact]
    public async Task JobWithoutATenantRunAgainAfterACrashBeforeItsCompletion_RunsTwice()
    {
        var row = Add("ok", tenant: false);
        _faulty.Throw(FaultyStore.Complete, times: 1);
        await StartAsync();
        await Runner().RunDueAsync(Ct);

        _clock.Advance(s_claimDuration + s_poll);
        await Runner().RunDueAsync(Ct);

        var completed = await SettledAsync(row, JobStatus.Succeeded, runs: 2);
        (completed.Job.ClaimNumber, completed.CompletedAt).Should().Be((2, (DateTimeOffset?)_clock.Now));
    }

    // The runner of the cron queue faults at its start, while those of the default and maintenance queues run on.
    [Fact]
    public async Task RunnerThatFaults_FaultsTheServiceAtOnce()
    {
        await Record.ExceptionAsync(() => StartAsync(new FaultingRegistry(new HeartbeatRegistry(_clock.TimeProvider), "yaf.job-runner.cron")));

        var execution = Runner().ExecuteTask!;

        await execution.Awaiting(task => task.WaitAsync(TimeSpan.FromSeconds(10), Ct)).Should().ThrowAsync<InvalidOperationException>()
            .WithMessage(FaultingRegistry.Message);
    }

    private JobRunner Runner() => _host!.Services.GetServices<IHostedService>().OfType<JobRunner>().Single();

    // The store's failure is logged as 5017, with the exception's type and not its message, which holds a value (12 §2 rule 3).
    private void ShouldBeLoggedByTypeOnly()
    {
        var record = Logs().Should().ContainSingle(r => r.Id.Id == TelemetryCatalog.JobRunnerFailed).Subject;
        (record.Level, record.GetStructuredStateValue("ExceptionType"), record.GetStructuredStateValue("Then")).Should()
            .Be((LogLevel.Error, typeof(InvalidOperationException).ToString(), "the job's claim expires and it is claimed again"));
        Logs().Should().NotContain(r => r.Message.Contains(FaultyStore.Value, StringComparison.Ordinal) || r.Exception != null);
    }

    private List<SecurityEvent> Parked() => [.. _events.Where(e => e.Type == SecurityEventTypes.JobsParked)];

    private IReadOnlyList<FakeLogRecord> Logs() => _host!.Services.GetFakeLogCollector().GetSnapshot();

    // Waits until the row has the status and the handler ran so often, and returns the row with the store's own columns.
    private async Task<InMemoryJobStore.Row> SettledAsync(StoredJob job, JobStatus status, int runs)
    {
        await UntilAsync(() => _runs.Count == runs && Stored(job).Status == status).ConfigureAwait(false);
        return Stored(job);
    }

    private InMemoryJobStore.Row Stored(StoredJob job) => _store.Rows.Single(row => row.Job.Id == job.Id);

    // Lets the job ask for a retry so often, moving the clock past each delay.
    private async Task RetriedAsync(StoredJob job, int times)
    {
        for (var run = 1; run < times; run++)
        {
            await SettledAsync(job, JobStatus.Pending, run).ConfigureAwait(false);
            await NextRunAsync(job, TimeSpan.FromMinutes(5), run + 1).ConfigureAwait(false);
        }
    }

    // Moves the clock by the delay and waits until the handler ran so often. A claim taken while the run before has settled but not yet
    // ended is kept and released once it has (plan 0034, T15), and the row then waits for the next poll, so the clock moves past one more.
    private async Task NextRunAsync(StoredJob job, TimeSpan delay, int runs)
    {
        var claim = Stored(job).Job.ClaimNumber;
        _clock.Advance(delay);
        await UntilAsync(() => _runs.Count == runs || Stored(job) is { Status: JobStatus.Pending } row && row.Job.ClaimNumber > claim)
            .ConfigureAwait(false);
        if (_runs.Count < runs)
        {
            _clock.Advance(s_poll);
            await UntilAsync(() => _runs.Count == runs).ConfigureAwait(false);
        }
    }

    // A runner of another instance claims the row for a millisecond and dies, as often as given, before this host starts.
    private async Task ClaimAndKillAsync(int times)
    {
        for (var claim = 0; claim < times; claim++)
        {
            await _store.ClaimAsync(new JobClaim(Killed, "default", 1, TimeSpan.FromMilliseconds(1)), Ct).ConfigureAwait(false);
            _clock.Advance(TimeSpan.FromSeconds(1));
        }
    }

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

    private StoredJob Add(string action, int maxAttempts = 3, string? key = null, string? payload = null, bool tenant = true)
    {
        var row = Row(action, maxAttempts, key, payload, tenant);
        _store.TryAdd(row);
        return row;
    }

    // A due row of the probe job of the default queue whose action says what the handler does; ids increase.
    private StoredJob Row(string action, int maxAttempts = 3, string? key = null, string? payload = null, bool tenant = true)
    {
        _clock.Advance(TimeSpan.FromMilliseconds(1));
        return new StoredJob(JobId.From(Guid.CreateVersion7(_clock.Now)), tenant ? s_tenant : null, "tests.probe", "default",
            payload ?? new JobPayloadSerializer().Write(new Probe(action), "tests.probe"), CorrelationId.New(), maxAttempts, _clock.Now)
        {
            DeduplicationKey = key,
        };
    }

    private async Task StartAsync(IHeartbeatRegistry? heartbeats = null)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Production });
        builder.Logging.AddFakeLogging();
        builder.Services.AddSingleton(_clock.TimeProvider).AddSingleton<ISecurityEventRecorder>(new Recorder(_events))
            .AddSingleton(heartbeats ?? new HeartbeatRegistry(_clock.TimeProvider))
            .AddScoped<IUnitOfWork>(_ => new FakeUnitOfWork())
            .AddSingleton<IJobStore>(_faulty)
            .AddSingleton<ICronOccurrenceStore>(new InMemoryCronOccurrenceStore(_clock.TimeProvider))
            .AddSingleton(JobHandlerRegistration.Create<Probe, FailureProbe<Probe>>())
            .AddScoped(_ => new FailureProbe<Probe>(_runs))
            .AddYafApplication(application => application.UsePipeline(pipeline => pipeline.UseDefaults()));
        builder.AddYafJobs(_ => { });
        _host = builder.Build();
        await _host.StartAsync(Ct).ConfigureAwait(false);
    }

    // The test's store, which throws, as often as a test asks, where it parks, reschedules or completes a job; the message holds a value.
    private sealed class FaultyStore(InMemoryJobStore store) : IJobStore
    {
        public const string Park = "park";
        public const string Reschedule = "reschedule";
        public const string Complete = "complete";
        public const string Value = "attendee-0001@example.test";

        private readonly ConcurrentDictionary<string, int> _throws = new(StringComparer.Ordinal);

        public void Throw(string call, int times) => _throws[call] = times;

        public bool TryAdd(StoredJob job) => store.TryAdd(job);

        public ValueTask<IReadOnlyList<StoredJob>> ClaimAsync(JobClaim claim, CancellationToken ct) => store.ClaimAsync(claim, ct);

        bool IJobStore.Complete(StoredJob job) => store.Complete(job);

        public ValueTask<bool> CompleteAsync(StoredJob job, CancellationToken ct) => Throws(Complete) ?? store.CompleteAsync(job, ct);

        public ValueTask<bool> RecordFailureAsync(StoredJob job, JobStatus status, int attempts, DateTimeOffset notBefore, string lastError,
                                                  CancellationToken ct) =>
            (status == JobStatus.Parked ? Throws(Park) : null) ?? store.RecordFailureAsync(job, status, attempts, notBefore, lastError, ct);

        public ValueTask<bool> RescheduleAsync(StoredJob job, DateTimeOffset notBefore, CancellationToken ct) =>
            Throws(Reschedule) ?? store.RescheduleAsync(job, notBefore, ct);

        public ValueTask ExtendClaimsAsync(IReadOnlyCollection<StoredJob> jobs, TimeSpan duration, CancellationToken ct) =>
            store.ExtendClaimsAsync(jobs, duration, ct);

        public ValueTask ReleaseClaimsAsync(IReadOnlyCollection<StoredJob> jobs, CancellationToken ct) => store.ReleaseClaimsAsync(jobs, ct);

        public ValueTask<JobBacklog> MeasureAsync(string queue, CancellationToken ct) => store.MeasureAsync(queue, ct);

        public ValueTask<int> PurgeAsync(DateTimeOffset before, CancellationToken ct) => store.PurgeAsync(before, ct);

        // Null while the call is not to throw.
        private ValueTask<bool>? Throws(string call) =>
            _throws.TryGetValue(call, out var left) && left > 0 && _throws.TryUpdate(call, left - 1, left)
                ? throw new InvalidOperationException(Value)
                : null;
    }

    // Refuses the heartbeat of one runner, so that the runner faults at its start.
    private sealed class FaultingRegistry(IHeartbeatRegistry registry, string refused) : IHeartbeatRegistry
    {
        public const string Message = "The heartbeat of this runner is refused.";

        public Heartbeat Register(string name, TimeSpan interval) =>
            name == refused ? throw new InvalidOperationException(Message) : registry.Register(name, interval);
    }

    private sealed class Recorder(ConcurrentQueue<SecurityEvent> events) : ISecurityEventRecorder
    {
        public void Record(SecurityEvent securityEvent) => events.Enqueue(securityEvent);
    }

    // Generic, so that the generated registry of this assembly does not list it. It records its run, then fails, throws, asks for a retry,
    // gives up or succeeds as its job's action says.
    [Timeout(60)]
    private sealed class FailureProbe<TJob>(ConcurrentQueue<JobContext> runs) : IJobHandler<TJob>
        where TJob : IJob
    {
        public ValueTask<Result> HandleAsync(TJob job, JobContext context, CancellationToken ct)
        {
            runs.Enqueue(context);
            return ValueTask.FromResult(((Probe)(object)job).Action switch
            {
                "fail" => Result.Failure(ApplicationErrors.ConcurrencyConflict.ToError()),
                "throw" => throw new InvalidOperationException("attendee-0001@example.test"),
                "retry" => JobErrors.Retry(TimeSpan.FromMinutes(5)),
                "abandon" => JobErrors.Abandon.ToError(),
                _ => Result.Success(),
            });
        }
    }
}
