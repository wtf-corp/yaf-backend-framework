using System.Diagnostics.Metrics;
using Infrastructure.Tests.Jobs.Fixtures;
using Infrastructure.Tests.Messaging.ConsumerFixtures;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Options;
using YAF.Application;
using YAF.Application.Context;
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
using YAF.Testing;

namespace Infrastructure.Tests.Jobs;

// 07 §1.1 (claim, own scope, wake-up), §4 (heartbeat), §5 items 2 and 5; 05 §4 (standing elevation); plan 0032, "A host without a store" and
// T23. Time is the test's clock: the runners wait on it, never on the wall clock.
public sealed class JobRunnerTests : IDisposable
{
    private static readonly TimeSpan s_poll = TimeSpan.FromSeconds(2);
    private static readonly TenantId s_tenant = TenantId.From(Guid.Parse("0193b2c4-0000-7000-8000-000000000001"));

    private readonly TestClock _clock = new(new DateTimeOffset(2026, 12, 16, 9, 0, 0, TimeSpan.Zero));
    private readonly Watch _watch = new();
    private readonly InMemoryJobStore _store;
    private IHost? _host;

    public JobRunnerTests() => _store = new InMemoryJobStore(_clock.TimeProvider);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _host?.Dispose();

    [Fact]
    public async Task DueJob_IsClaimedAndRunOnce()
    {
        var row = Add("default");

        await StartAsync();
        await _watch.UntilAsync(watch => watch.Runs.Count == 1, Ct);
        var claims = _watch.ClaimsOf("default");
        _clock.Advance(s_poll);
        await _watch.UntilAsync(watch => watch.ClaimsOf("default") > claims, Ct);

        _watch.Runs.Should().ContainSingle().Which.Job.JobId.Should().Be(row.Id);
        var stored = _store.Rows.Should().ContainSingle().Subject;
        (stored.Status, stored.Job.ClaimNumber).Should().Be((JobStatus.Succeeded, 1));
        stored.Job.ClaimedBy.Should().StartWith("job-runner:default:");
    }

    [Fact]
    public async Task OneRunnerPerQueue_ClaimsOnlyItsQueue()
    {
        Add("default");
        Add("maintenance");
        Add("reports");

        await StartAsync();
        await _watch.UntilAsync(watch => watch.Runs.Count == 2, Ct);

        _watch.Runs.Select(run => run.Job.Queue).Should().BeEquivalentTo("default", "maintenance");
        _watch.Claims.Select(claim => claim.Queue).Distinct().Should().BeEquivalentTo("default", "cron", "maintenance");
        _watch.Claims.Should().OnlyContain(claim => claim.Holder.StartsWith($"job-runner:{claim.Queue}:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Elevation_IsRecordedOnceAtStart()
    {
        await StartAsync();
        await _watch.UntilAsync(watch => watch.Claims.Select(claim => claim.Queue).Distinct().Count() == 3, Ct);
        _clock.Advance(s_poll);
        await _watch.UntilAsync(watch => watch.ClaimsOf("default") >= 2, Ct);
        await _watch.UntilAsync(watch => watch.Events.Any(e => e.Reason == "cron-trigger"), Ct);

        var started = _watch.Events.Where(e => e.Type == SecurityEventTypes.ElevationStarted).Select(e => e.Reason);

        started.Should().BeEquivalentTo(
            ["job-runner", "job-runner", "job-runner", "cron-trigger"],
            "one runner for each of default, cron and maintenance, and the trigger of yaf.jobs.purge");
    }

    [Fact]
    public async Task Handler_DoesNotSeeTheRunnersElevation()
    {
        Add("default");

        await StartAsync();
        await _watch.UntilAsync(watch => watch.Runs.Count == 1, Ct);

        var run = _watch.Runs.Single();
        (run.CrossTenant, run.Context.Actor.Name, run.Context.TenantId).Should().Be((false, "job:tests.probe", (TenantId?)s_tenant));
    }

    [Fact]
    public async Task Signal_WakesTheRunnerBeforeThePoll()
    {
        await StartAsync();
        await _watch.UntilAsync(watch => watch.ClaimsOf("default") >= 1, Ct);
        Add("default");

        _host!.Services.GetRequiredService<IJobSignal>().Notify();

        await _watch.UntilAsync(watch => watch.Runs.Count == 1, Ct);
        _clock.Now.Should().Be(new DateTimeOffset(2026, 12, 16, 9, 0, 0, TimeSpan.Zero));
    }

    // Idle runners beat on each poll, so four intervals after registration none is stalled (07 §4, §5 item 5).
    [Fact]
    public async Task Runner_BeatsItsHeartbeat()
    {
        await StartAsync();
        await _watch.UntilAsync(watch => watch.Claims.Select(claim => claim.Queue).Distinct().Count() == 3, Ct);
        var heartbeats = _host!.Services.GetRequiredService<HeartbeatRegistry>();
        await AdvanceOnePollAsync();
        await AdvanceOnePollAsync();
        await AdvanceOnePollAsync();
        await AdvanceOnePollAsync();

        heartbeats.AnyStalled().Should().BeFalse();
        heartbeats.Invoking(registry => registry.Register("yaf.job-runner.default", s_poll)).Should().Throw<InvalidOperationException>();
    }

    // A runner whose one slot a handler holds waits for its own handler, which is bounded by its timeout: it is not stuck, so it beats once per
    // poll interval while it waits (07 §4; plan 0034, T14). The heartbeat of default is registered here with a third of the interval, so that
    // it counts as stalled after one poll without a beat; the runner must have beaten after each of ten polls.
    [Fact]
    public async Task RunnerWhoseSlotsStayTaken_StaysLive()
    {
        Add("default", "wait");
        var heartbeats = new TightHeartbeat(new HeartbeatRegistry(_clock.TimeProvider), "yaf.job-runner.default");

        await StartAsync(configure: options => options.Queues["default"].MaxConcurrency = 1, heartbeats: heartbeats);
        await _watch.UntilAsync(watch => watch.Runs.Count == 1, Ct);
        var beatenAfter = new List<bool>();
        for (var poll = 0; poll < 10; poll++)
        {
            _clock.Advance(s_poll);
            beatenAfter.Add(await BeatenAsync(heartbeats.Watched!));
        }

        beatenAfter.Should().AllSatisfy(beaten => beaten.Should().BeTrue());
        _watch.Runs.Should().ContainSingle();
    }

    // 07 §1.1: each queue of Jobs:Queues has a runner, also one configured beside default, cron and maintenance (#1714 F4).
    [Fact]
    public async Task FurtherQueueOfJobsQueues_GetsARunner()
    {
        var row = Add("reports");

        await StartAsync(configure: options => options.Queues["reports"] = new JobQueueOptions());
        await _watch.UntilAsync(watch => watch.Runs.Count == 1, Ct);

        _watch.Runs.Single().Job.JobId.Should().Be(row.Id);
        _watch.Claims.Where(claim => claim.Queue == "reports")
            .Should().NotBeEmpty().And.OnlyContain(claim => claim.Holder.StartsWith("job-runner:reports:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task MigratorHost_RunsNoRunner()
    {
        Add("default");

        await StartAsync(migrator: true);
        var runner = _host!.Services.GetServices<IHostedService>().OfType<JobRunner>().Single();
        await runner.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        (_watch.Claims.Count, _watch.Events.Count).Should().Be((0, 0));
    }

    [Fact]
    public async Task HostWithAddYafJobsAndNoJobStore_FailsTheStartNamingUseJobs()
    {
        var start = () => StartAsync(withStore: false);

        (await start.Should().ThrowAsync<OptionsValidationException>()).Which.Message.Should().Contain("jobs-store").And.Contain("UseJobs");
    }

    [Fact]
    public async Task MigratorHostWithoutAJobStore_Starts()
    {
        await StartAsync(migrator: true, withStore: false);

        var runner = _host!.Services.GetServices<IHostedService>().OfType<JobRunner>().Single();
        await runner.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10), Ct);
    }

    // The message of a store's exception may hold a value of a row (12 §2 rule 3), so only its type is logged.
    [Fact]
    public async Task FailingStore_IsLoggedByTypeAndTheNextCycleClaims()
    {
        Add("default");
        _watch.FailNextClaimOf("default", new InvalidOperationException("attendee-0001@example.test"));
        await StartAsync();
        await _watch.UntilAsync(watch => watch.ClaimsOf("default") >= 1, Ct);

        _clock.Advance(s_poll);

        await _watch.UntilAsync(watch => watch.Runs.Count == 1, Ct);
        var logs = _host!.Services.GetFakeLogCollector().GetSnapshot();
        var record = logs.Should().ContainSingle(r => r.Id.Id == TelemetryCatalog.JobRunnerFailed).Subject;
        (record.Level, record.GetStructuredStateValue("ExceptionType")).Should().Be((LogLevel.Error, typeof(InvalidOperationException).ToString()));
        record.Message.Should().Be("A run of the job runner of queue default failed with System.InvalidOperationException; the next run claims again");
        logs.Should().NotContain(r => r.Message.Contains("attendee-0001", StringComparison.Ordinal) || r.Exception != null);
    }

    // A claim not released expires after Jobs:ClaimDuration anyway, so the release at stop waits no longer than that for a store that does not
    // answer, and gives up logged by type (#1715 F3; plan 0034, T17).
    [Fact]
    public async Task ReleaseThatDoesNotAnswer_EndsTheStopAfterTheClaimDuration()
    {
        Add("default", "wait");
        await StartAsync();
        await _watch.UntilAsync(watch => watch.Runs.Count == 1, Ct);
        _watch.HangReleases();

        using var shutdownTimeout = new CancellationTokenSource();
        var stop = _host!.StopAsync(shutdownTimeout.Token);
        await shutdownTimeout.CancelAsync();
        await _watch.UntilAsync(watch => watch.Releases == 1, Ct);
        _clock.Advance(TimeSpan.FromMinutes(1) - TimeSpan.FromMilliseconds(1));
        var stoppedBefore = stop.IsCompleted;
        _clock.Advance(TimeSpan.FromMilliseconds(1));
        await stop.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        stoppedBefore.Should().BeFalse();
        var record = Logs().Should().ContainSingle(r => r.Id.Id == TelemetryCatalog.JobRunnerFailed).Subject;
        (record.Level, record.GetStructuredStateValue("ExceptionType")).Should().Be((LogLevel.Error, typeof(TaskCanceledException).ToString()));
        record.Message.Should().EndWith("; the job's claim expires and it is claimed again");
    }

    // A release that throws at once frees the gate all the same, so a handler that outlived the shutdown timeout still settles; the claim
    // was not released, so its failure is recorded.
    [Fact]
    public async Task ReleaseThatThrowsAtOnce_LeavesTheGateFree()
    {
        Add("default", "late");
        await StartAsync();
        await _watch.UntilAsync(watch => watch.Runs.Count == 1, Ct);
        _watch.FailReleases(new InvalidOperationException("attendee-0001@example.test"));

        await StopAfterTheShutdownTimeoutAsync();
        _watch.Late.SetResult();

        await UntilAsync(() => Logs().Any(r => r.Id.Id == TelemetryCatalog.JobFailed));
        Logs().Should().ContainSingle(r => r.Id.Id == TelemetryCatalog.JobRunnerFailed)
            .Which.GetStructuredStateValue("ExceptionType").Should().Be(typeof(InvalidOperationException).ToString());
    }

    // An exception other than a cancellation that escapes a run the shutdown timeout cancelled is settled as a failure, so logged by its type
    // only (#1715 F1). The duration of the attempt is measured outside the handler's try, so a listener that throws there makes it escape.
    [Fact]
    public async Task ExceptionDuringTheStop_IsLoggedByType()
    {
        Add("default", "late");
        await StartAsync();
        using var listener = ThrowOnTheDuration(new InvalidOperationException("attendee-0001@example.test"));
        await _watch.UntilAsync(watch => watch.Runs.Count == 1, Ct);

        await StopAfterTheShutdownTimeoutAsync();
        _watch.Late.SetResult();

        await UntilAsync(() => Logs().Any(r => r.Message.Contains(typeof(InvalidOperationException).ToString(), StringComparison.Ordinal)));
        Logs().Should().NotContain(r => r.Message.Contains("attendee-0001", StringComparison.Ordinal) || r.Exception != null);
    }

    // The standing scope, its elevation and its gate outlive the loop until the last run has ended, so a handler that ends after the stop
    // settles through them: its claim was released, so its outcome is dropped, logged as a warning, and nothing is logged as an error (#1716
    // F4). The store is scoped, as the EF store is, and refuses a write once its scope is disposed or outside the elevation; the recorder
    // reads the scope's execution context, so the elevation ends while it is set.
    [Fact]
    public async Task HandlerThatOutlivesTheShutdownTimeout_SettlesWithoutAnErrorLog()
    {
        var row = Add("default", "late");
        await StartAsync(scopedStore: true);
        await _watch.UntilAsync(watch => watch.Runs.Count == 1, Ct);

        await StopAfterTheShutdownTimeoutAsync();
        _watch.Late.SetResult();

        await UntilAsync(() => Logs().Any(r => r.Level == LogLevel.Error || r.Message.Contains("is dropped", StringComparison.Ordinal)));
        await _watch.UntilAsync(watch => watch.Events.Count(e => e is { Type: SecurityEventTypes.ElevationEnded, Reason: "job-runner" }) == 3, Ct);
        _watch.Events.Where(e => e.Type == SecurityEventTypes.ElevationEnded).Should().OnlyContain(e => e.Origin != null);
        Logs().Should().NotContain(r => r.Level >= LogLevel.Error);
        var dropped = Logs().Should().ContainSingle(r => r.Id.Id == TelemetryCatalog.JobRunnerFailed).Subject;
        (dropped.Level, dropped.GetStructuredStateValue("JobId")).Should().Be((LogLevel.Warning, row.Id.ToString()));
    }

    // While it drains, a runner claims no more, even with free slots, a due row, a signal and polls passing, nor once its last handler ended
    // (#1715 F5).
    [Fact]
    public async Task DrainingRunner_ClaimsNoMore()
    {
        Add("default", "late");
        await StartAsync();
        await _watch.UntilAsync(watch => watch.Runs.Count == 1 && watch.ClaimsOf("default") >= 2, Ct);

        using var shutdownTimeout = new CancellationTokenSource();
        var stop = _host!.StopAsync(shutdownTimeout.Token);
        await UntilAsync(() => _watch.Stopping.IsCancellationRequested);
        var claims = _watch.ClaimsOf("default");
        var due = Add("default");
        _host.Services.GetRequiredService<IJobSignal>().Notify();
        for (var poll = 0; poll < 3; poll++)
        {
            _clock.Advance(s_poll);
        }

        var drainedEarly = stop.IsCompleted;
        _watch.Late.SetResult();
        await stop.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        drainedEarly.Should().BeFalse();
        _watch.ClaimsOf("default").Should().Be(claims);
        var stored = _store.Rows.Single(r => r.Job.Id == due.Id);
        (stored.Status, stored.Job.ClaimNumber).Should().Be((JobStatus.Pending, 0));
    }

    // Moves the clock by one poll interval and waits until the runner of each queue has claimed again, so has beaten.
    private async Task AdvanceOnePollAsync()
    {
        var claims = _watch.Claims.GroupBy(claim => claim.Queue).ToDictionary(group => group.Key, group => group.Count());
        _clock.Advance(s_poll);
        await _watch.UntilAsync(watch => claims.All(queue => watch.ClaimsOf(queue.Key) > queue.Value), Ct).ConfigureAwait(false);
    }

    // Waits, on the wall clock and at most ten seconds, until the heartbeat is no longer stalled, so until the runner has beaten at the clock's
    // present time; false when it has not.
    private static async Task<bool> BeatenAsync(Heartbeat heartbeat)
    {
        for (var attempt = 0; attempt < 1000 && heartbeat.IsStalled(); attempt++)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(10), Ct).ConfigureAwait(false);
        }

        return !heartbeat.IsStalled();
    }

    private IReadOnlyList<FakeLogRecord> Logs() => _host!.Services.GetFakeLogCollector().GetSnapshot();

    // Asks the host to stop with a shutdown timeout that has ended, so the handlers are cancelled, and waits until it has stopped.
    private async Task StopAfterTheShutdownTimeoutAsync()
    {
        using var shutdownTimeout = new CancellationTokenSource();
        var stop = _host!.StopAsync(shutdownTimeout.Token);
        await shutdownTimeout.CancelAsync().ConfigureAwait(false);
        await stop.WaitAsync(TimeSpan.FromSeconds(10), Ct).ConfigureAwait(false);
    }

    // Throws the exception once, from the measurement of the duration of an attempt of the probe job in this test's host.
    private MeterListener ThrowOnTheDuration(Exception exception)
    {
        var meters = _host!.Services.GetRequiredService<IMeterFactory>();
        var armed = 1;
        var listener = new MeterListener
        {
            InstrumentPublished = (instrument, listener) =>
            {
                if (ReferenceEquals(instrument.Meter.Scope, meters) && instrument.Name == TelemetryCatalog.JobsDurationMetric)
                {
                    listener.EnableMeasurementEvents(instrument);
                }
            },
        };
        listener.SetMeasurementEventCallback<double>((_, _, tags, _) =>
        {
            foreach (var tag in tags)
            {
                if (tag is { Key: "job_name", Value: "tests.probe" } && Interlocked.Exchange(ref armed, 0) == 1)
                {
                    throw exception;
                }
            }
        });
        listener.Start();
        return listener;
    }

    // Waits until the condition holds, on the wall clock and at most ten seconds; the logs and the store change from the runner's tasks.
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

    // A due row of the probe job in the tenant above, as the scheduler writes it.
    private StoredJob Add(string queue, string action = "ok")
    {
        var row = new StoredJob(JobId.From(Guid.CreateVersion7(_clock.Now)), s_tenant, "tests.probe", queue,
            new JobPayloadSerializer().Write(new Probe(action), "tests.probe"), CorrelationId.New(), 3, _clock.Now);
        _store.TryAdd(row);
        return row;
    }

    // A host with AddYafApplication, AddYafJobs with the probe job, the test's clock, recorder and heartbeat registry (or the one given), the
    // options as configure changes them, and the in-memory store seen through the watch unless withStore is false, one per scope if
    // scopedStore is true.
    private async Task StartAsync(bool migrator = false, bool withStore = true, Action<JobsOptions>? configure = null,
                                  IHeartbeatRegistry? heartbeats = null, bool scopedStore = false)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Production });
        builder.Logging.AddFakeLogging();
        builder.Services.AddSingleton(_clock.TimeProvider).AddSingleton<ISecurityEventRecorder>(_watch)
            .AddSingleton(new HeartbeatRegistry(_clock.TimeProvider))
            .AddSingleton<IHeartbeatRegistry>(provider => heartbeats ?? provider.GetRequiredService<HeartbeatRegistry>())
            .Configure<JobsOptions>(options => configure?.Invoke(options))
            .AddScoped<IUnitOfWork>(_ => new FakeUnitOfWork())
            .AddSingleton(JobHandlerRegistration.Create<Probe, RunnerProbe<Probe>>())
            .AddScoped(provider => new RunnerProbe<Probe>(_watch, provider.GetRequiredService<IExecutionContextAccessor>(),
                provider.GetRequiredService<ITenantScope>()))
            .AddYafApplication(application => application.UsePipeline(pipeline => pipeline.UseDefaults()));
        if (withStore)
        {
            _ = scopedStore
                ? builder.Services.AddScoped<IJobStore>(provider => new WatchedStore(_store, _watch, provider.GetRequiredService<ITenantScope>()))
                    .AddScoped<ISecurityEventRecorder>(provider => new InContext(_watch, provider.GetRequiredService<IExecutionContextAccessor>()))
                : builder.Services.AddSingleton<IJobStore>(_ => new WatchedStore(_store, _watch));
            builder.Services.AddSingleton<ICronOccurrenceStore>(new InMemoryCronOccurrenceStore(_clock.TimeProvider));
        }

        builder.AddYafJobs(_ => { });
        if (migrator)
        {
            builder.Services.Add(ServiceDescriptor.Singleton(typeof(IHostedService), MigratorWorker.StandIn()));
        }

        _host = builder.Build();
        await _host.StartAsync(Ct).ConfigureAwait(false);
    }

    private sealed record Run(IExecutionContext Context, JobContext Job, bool CrossTenant);

    // What the runners did: the claims they asked of the store, the runs of the probe handler and the security events; UntilAsync completes
    // once a condition holds.
    private sealed class Watch : ISecurityEventRecorder
    {
        private readonly Lock _gate = new();
        private readonly List<JobClaim> _claims = [];
        private readonly List<Run> _runs = [];
        private readonly List<SecurityEvent> _events = [];
        private readonly List<(Func<Watch, bool> Condition, TaskCompletionSource Reached)> _waiters = [];
        private (string Queue, Exception Failure)? _failNextClaim;
        private bool _hangReleases;
        private Exception? _releaseFailure;
        private int _releases;

        // Opens the handlers of the action "late".
        public TaskCompletionSource Late { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        // The token of the last claim of the default queue: the runner's stopping token.
        public CancellationToken Stopping { get; private set; }

        public int Releases => Read(() => _releases);

        public List<JobClaim> Claims => Read(_claims);

        public List<Run> Runs => Read(_runs);

        public List<SecurityEvent> Events => Read(_events);

        public int ClaimsOf(string queue) => Claims.Count(claim => claim.Queue == queue);

        public void FailNextClaimOf(string queue, Exception failure) => _failNextClaim = (queue, failure);

        public void Record(SecurityEvent securityEvent) => Change(() => _events.Add(securityEvent));

        public void Ran(Run run) => Change(() => _runs.Add(run));

        // From now on a release of claims never returns, whatever its token.
        public void HangReleases() => Change(() => _hangReleases = true);

        // From now on a release of claims throws the failure at once.
        public void FailReleases(Exception failure) => Change(() => _releaseFailure = failure);

        // Records the release; a task that never completes once HangReleases was called, else null; throws the failure set by FailReleases.
        public Task? Released()
        {
            var hang = false;
            Change(() => (_releases, hang) = (_releases + 1, _hangReleases));
            return _releaseFailure is { } failure ? throw failure : hang ? new TaskCompletionSource().Task : null;
        }

        // Records the claim and its token; throws the failure set for its queue once.
        public void Claimed(JobClaim claim, CancellationToken ct)
        {
            Exception? failure = null;
            Change(() =>
            {
                _claims.Add(claim);
                Stopping = claim.Queue == "default" ? ct : Stopping;
                if (_failNextClaim is { } fail && fail.Queue == claim.Queue)
                {
                    (failure, _failNextClaim) = (fail.Failure, null);
                }
            });
            if (failure is not null)
            {
                throw failure;
            }
        }

        public Task UntilAsync(Func<Watch, bool> condition, CancellationToken ct)
        {
            var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Change(() => _waiters.Add((condition, reached)));
            return reached.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
        }

        private List<T> Read<T>(List<T> list)
        {
            lock (_gate)
            {
                return [.. list];
            }
        }

        private T Read<T>(Func<T> read)
        {
            lock (_gate)
            {
                return read();
            }
        }

        private void Change(Action change)
        {
            lock (_gate)
            {
                change();
                foreach (var waiter in _waiters.Where(waiter => waiter.Condition(this)).ToList())
                {
                    _waiters.Remove(waiter);
                    waiter.Reached.SetResult();
                }
            }
        }
    }

    // Registers the heartbeat of the watched name with a third of its interval, so that it is stalled after one interval without a beat, and
    // keeps it; the others as asked.
    private sealed class TightHeartbeat(HeartbeatRegistry inner, string watched) : IHeartbeatRegistry
    {
        public Heartbeat? Watched { get; private set; }

        public Heartbeat Register(string name, TimeSpan interval)
        {
            if (name != watched)
            {
                return inner.Register(name, interval);
            }

            Watched = inner.Register(name, interval / 3);
            return Watched;
        }
    }

    // The in-memory store, with each claim recorded by the watch first.
    // Given the scope's tenant scope, it is registered scoped and refuses to record a failure once disposed or outside an elevation.
    private sealed class WatchedStore(InMemoryJobStore inner, Watch watch, ITenantScope? tenants = null) : IJobStore, IDisposable
    {
        private bool _disposed;

        public void Dispose() => _disposed = true;

        public bool TryAdd(StoredJob job) => inner.TryAdd(job);

        public ValueTask<IReadOnlyList<StoredJob>> ClaimAsync(JobClaim claim, CancellationToken ct)
        {
            watch.Claimed(claim, ct);
            return inner.ClaimAsync(claim, ct);
        }

        public bool Complete(StoredJob job) => inner.Complete(job);

        public ValueTask<bool> CompleteAsync(StoredJob job, CancellationToken ct) => inner.CompleteAsync(job, ct);

        public ValueTask<bool> RecordFailureAsync(StoredJob job, JobStatus status, int attempts, DateTimeOffset notBefore, string lastError,
                                                  CancellationToken ct)
        {
            ObjectDisposedException.ThrowIf(tenants is not null && _disposed, this);
            return tenants is { IsCrossTenant: false }
                ? throw new InvalidOperationException("A failure is recorded outside the runner's elevation.")
                : inner.RecordFailureAsync(job, status, attempts, notBefore, lastError, ct);
        }

        public ValueTask<bool> RescheduleAsync(StoredJob job, DateTimeOffset notBefore, CancellationToken ct) => inner.RescheduleAsync(job, notBefore, ct);

        public ValueTask ExtendClaimsAsync(IReadOnlyCollection<StoredJob> jobs, TimeSpan duration, CancellationToken ct) =>
            inner.ExtendClaimsAsync(jobs, duration, ct);

        public ValueTask ReleaseClaimsAsync(IReadOnlyCollection<StoredJob> jobs, CancellationToken ct) =>
            watch.Released() is { } hang ? new ValueTask(hang) : inner.ReleaseClaimsAsync(jobs, ct);

        public ValueTask<JobBacklog> MeasureAsync(string queue, CancellationToken ct) => inner.MeasureAsync(queue, ct);

        public ValueTask<int> PurgeAsync(DateTimeOffset before, CancellationToken ct) => inner.PurgeAsync(before, ct);
    }

    // The recorder as the scope's writer is: the event takes the origin of the scope's execution context, which must be set.
    private sealed class InContext(Watch watch, IExecutionContextAccessor accessor) : ISecurityEventRecorder
    {
        public void Record(SecurityEvent securityEvent) => watch.Record(securityEvent with { Origin = accessor.Current.Origin });
    }

    // Generic, so that the generated registry of this assembly does not list it. It records the context it ran in and whether its scope is
    // elevated, waits until the host stops for the action "wait", and for the action "late" waits, whatever its token, until the watch opens
    // Late and then fails with a conflict.
    [Timeout(60)]
    private sealed class RunnerProbe<TJob>(Watch watch, IExecutionContextAccessor accessor, ITenantScope tenants) : IJobHandler<TJob>
        where TJob : IJob
    {
        public async ValueTask<Result> HandleAsync(TJob job, JobContext context, CancellationToken ct)
        {
            watch.Ran(new Run(accessor.Current, context, tenants.IsCrossTenant));
            if ((job as Probe)?.Action == "wait")
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, ct).ConfigureAwait(false);
            }

            if ((job as Probe)?.Action == "late")
            {
                await watch.Late.Task.ConfigureAwait(false);
                return Result.Failure(ApplicationErrors.ConcurrencyConflict.ToError());
            }

            return Result.Success();
        }
    }
}
