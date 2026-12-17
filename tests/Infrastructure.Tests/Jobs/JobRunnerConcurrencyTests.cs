using System.Collections.Concurrent;
using Infrastructure.Tests.Jobs.Fixtures;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using YAF.Application;
using YAF.Application.Jobs;
using YAF.Application.Pipeline;
using YAF.Application.Registration;
using YAF.Application.UnitOfWork;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Infrastructure.Health;
using YAF.Infrastructure.Jobs;
using YAF.Infrastructure.Jobs.Cron;
using YAF.Testing;

namespace Infrastructure.Tests.Jobs;

// 07 §1.1 (MaxConcurrency; at stop the runner claims no more, waits for its running handlers within the host's shutdown timeout and releases
// the claims it still holds), §5 item 2; plan 0032, "Claims" and T24. The clock is the test's and never moves, so only a claimed batch, a
// freed slot or the stop makes the runner claim again; each handler waits on a gate of its own until the test opens it.
public sealed class JobRunnerConcurrencyTests : IDisposable
{
    private readonly TestClock _clock = new(new DateTimeOffset(2026, 12, 16, 9, 0, 0, TimeSpan.Zero));
    private readonly Gates _gates = new();
    private readonly ConcurrentQueue<int> _claims = new();
    private readonly InMemoryJobStore _store;
    private IHost? _host;

    public JobRunnerConcurrencyTests() => _store = new InMemoryJobStore(_clock.TimeProvider);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _host?.Dispose();

    [Fact]
    public async Task MaxConcurrency_BoundsTheRunningHandlers()
    {
        var jobs = new[] { Add("a"), Add("b"), Add("c") };

        await StartAsync(maxConcurrency: 2);
        await _gates.UntilRunningAsync(2);
        var thirdWhileTwoRun = StatusOf(jobs[2]);
        _gates.Open("a");
        _gates.Open("b");
        await _gates.UntilRunningAsync(1);
        _gates.Open("c");
        await UntilAsync(() => jobs.All(job => StatusOf(job) == JobStatus.Succeeded));

        thirdWhileTwoRun.Should().Be(JobStatus.Pending);
        _gates.MostAtOnce.Should().Be(2);
    }

    [Fact]
    public async Task Handlers_RunSideBySideUpToTheBound()
    {
        Add("a");
        Add("b");
        Add("c");

        await StartAsync(maxConcurrency: 3);

        await _gates.UntilRunningAsync(3);
        _gates.Started.Should().BeEquivalentTo("a", "b", "c");
    }

    [Fact]
    public async Task Claim_AsksOnlyForTheFreeSlots()
    {
        foreach (var gate in new[] { "a", "b", "c", "d", "e" })
        {
            Add(gate);
        }

        await StartAsync(maxConcurrency: 4);
        await _gates.UntilRunningAsync(4);
        _gates.Open("a");
        await UntilAsync(() => _gates.Started.Contains("e"));

        _claims.Should().Equal(4, 1);
    }

    [Fact]
    public async Task Stop_ClaimsNoMore()
    {
        await StartAsync(maxConcurrency: 4);
        await UntilAsync(() => !_claims.IsEmpty);

        await _host!.StopAsync(Ct);
        var claims = _claims.Count;
        var row = Add("a");
        _host.Services.GetRequiredService<IJobSignal>().Notify();
        _clock.Advance(TimeSpan.FromMinutes(1));

        (_claims.Count, StatusOf(row)).Should().Be((claims, JobStatus.Pending));
        _host.Services.GetServices<IHostedService>().OfType<JobRunner>().Single().ExecuteTask!.IsCompleted.Should().BeTrue();
    }

    [Fact]
    public async Task Stop_WaitsForTheRunningHandlers()
    {
        var row = Add("a");
        await StartAsync(maxConcurrency: 4);
        await _gates.UntilRunningAsync(1);

        var stop = _host!.StopAsync(Ct);
        var stoppedWhileRunning = stop.IsCompleted;
        _gates.Open("a");
        await stop.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        stoppedWhileRunning.Should().BeFalse();
        (StatusOf(row), _gates.Cancelled.IsEmpty).Should().Be((JobStatus.Succeeded, true));
    }

    [Fact]
    public async Task Stop_ReleasesTheClaimsItStillHolds()
    {
        var row = Add("a");
        await StartAsync(maxConcurrency: 4);
        await _gates.UntilRunningAsync(1);

        using var shutdownTimeout = new CancellationTokenSource();
        var stop = _host!.StopAsync(shutdownTimeout.Token);
        await shutdownTimeout.CancelAsync();
        await stop.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        // The stop no longer waits for the cancelled handler, so it may still be on its way into Cancelled.
        await UntilAsync(() => !_gates.Cancelled.IsEmpty);

        var stored = _store.Rows.Single(r => r.Job.Id == row.Id);
        (stored.Status, stored.Job.ClaimedBy, stored.Job.Attempts, stored.Job.ClaimNumber).Should().Be((JobStatus.Pending, (string?)null, 0, 1));
        _gates.Cancelled.Should().Equal("a");
    }

    [Fact]
    public async Task SlowHandler_DoesNotHoldBackTheOthers()
    {
        var slow = Add("slow");
        var quick = new[] { Add("q1"), Add("q2"), Add("q3") };
        foreach (var job in new[] { "q1", "q2", "q3" })
        {
            _gates.Open(job);
        }

        await StartAsync(maxConcurrency: 2);

        await UntilAsync(() => quick.All(job => StatusOf(job) == JobStatus.Succeeded));
        StatusOf(slow).Should().Be(JobStatus.Running);
    }

    private JobStatus StatusOf(StoredJob job) => _store.Rows.Single(row => row.Job.Id == job.Id).Status;

    // Waits until the condition holds; the store and the gates change from the runner's tasks.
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

    // A due row of the probe job of the default queue whose action names its gate; ids increase, so rows are claimed in the order added.
    private StoredJob Add(string gate)
    {
        _clock.Advance(TimeSpan.FromMilliseconds(1));
        var row = new StoredJob(JobId.From(Guid.CreateVersion7(_clock.Now)), TenantId.From(Guid.CreateVersion7(_clock.Now)), "tests.probe",
            "default", new JobPayloadSerializer().Write(new Probe(gate), "tests.probe"), CorrelationId.New(), 3, _clock.Now);
        _store.TryAdd(row);
        return row;
    }

    private async Task StartAsync(int maxConcurrency)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Production });
        builder.Services.AddLogging().AddSingleton(_clock.TimeProvider).AddSingleton(new HeartbeatRegistry(_clock.TimeProvider))
            .AddSingleton<IHeartbeatRegistry>(provider => provider.GetRequiredService<HeartbeatRegistry>())
            .AddScoped<IUnitOfWork>(_ => new FakeUnitOfWork())
            .AddSingleton<IJobStore>(new CountingStore(_store, _claims))
            .AddSingleton<ICronOccurrenceStore>(new InMemoryCronOccurrenceStore(_clock.TimeProvider))
            .AddSingleton(JobHandlerRegistration.Create<Probe, GatedProbe<Probe>>())
            .AddScoped(_ => new GatedProbe<Probe>(_gates))
            .AddYafApplication(application => application.UsePipeline(pipeline => pipeline.UseDefaults()));
        builder.AddYafJobs(_ => { });
        builder.Services.Configure<JobsOptions>(options => options.Queues["default"].MaxConcurrency = maxConcurrency);
        _host = builder.Build();
        await _host.StartAsync(Ct).ConfigureAwait(false);
    }

    // The gates of the handlers by name: which started, how many run at once and at most, and which saw their run cancelled.
    private sealed class Gates
    {
        private readonly Lock _lock = new();
        private readonly ConcurrentDictionary<string, TaskCompletionSource> _gates = new(StringComparer.Ordinal);
        private int _running;

        public ConcurrentQueue<string> Started { get; } = new();

        public ConcurrentQueue<string> Cancelled { get; } = new();

        public int MostAtOnce { get; private set; }

        public void Open(string name) => Gate(name).TrySetResult();

        public async Task PassAsync(string name, CancellationToken ct)
        {
            lock (_lock)
            {
                Started.Enqueue(name);
                MostAtOnce = Math.Max(MostAtOnce, ++_running);
            }

            try
            {
                await Gate(name).Task.WaitAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                Cancelled.Enqueue(name);
                throw;
            }
            finally
            {
                lock (_lock)
                {
                    _running--;
                }
            }
        }

        // Waits until exactly this many handlers run.
        public Task UntilRunningAsync(int count) => UntilAsync(() =>
        {
            lock (_lock)
            {
                return _running == count;
            }
        });

        private TaskCompletionSource Gate(string name) =>
            _gates.GetOrAdd(name, static _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
    }

    // The in-memory store, with the batch size of each claim of the default queue recorded first.
    private sealed class CountingStore(InMemoryJobStore inner, ConcurrentQueue<int> claims) : IJobStore
    {
        public bool TryAdd(StoredJob job) => inner.TryAdd(job);

        public ValueTask<IReadOnlyList<StoredJob>> ClaimAsync(JobClaim claim, CancellationToken ct)
        {
            if (claim.Queue == "default")
            {
                claims.Enqueue(claim.BatchSize);
            }

            return inner.ClaimAsync(claim, ct);
        }

        public bool Complete(StoredJob job) => inner.Complete(job);

        public ValueTask<bool> CompleteAsync(StoredJob job, CancellationToken ct) => inner.CompleteAsync(job, ct);

        public ValueTask<bool> RecordFailureAsync(StoredJob job, JobStatus status, int attempts, DateTimeOffset notBefore, string lastError,
                                                  CancellationToken ct) =>
            inner.RecordFailureAsync(job, status, attempts, notBefore, lastError, ct);

        public ValueTask<bool> RescheduleAsync(StoredJob job, DateTimeOffset notBefore, CancellationToken ct) => inner.RescheduleAsync(job, notBefore, ct);

        public ValueTask ExtendClaimsAsync(IReadOnlyCollection<StoredJob> jobs, TimeSpan duration, CancellationToken ct) =>
            inner.ExtendClaimsAsync(jobs, duration, ct);

        public ValueTask ReleaseClaimsAsync(IReadOnlyCollection<StoredJob> jobs, CancellationToken ct) => inner.ReleaseClaimsAsync(jobs, ct);

        public ValueTask<JobBacklog> MeasureAsync(string queue, CancellationToken ct) => inner.MeasureAsync(queue, ct);

        public ValueTask<int> PurgeAsync(DateTimeOffset before, CancellationToken ct) => inner.PurgeAsync(before, ct);
    }

    // Generic, so that the generated registry of this assembly does not list it. It waits on the gate its job's action names.
    [Timeout(60)]
    private sealed class GatedProbe<TJob>(Gates gates) : IJobHandler<TJob>
        where TJob : IJob
    {
        public async ValueTask<Result> HandleAsync(TJob job, JobContext context, CancellationToken ct)
        {
            await gates.PassAsync(((Probe)(object)job).Action, ct).ConfigureAwait(false);
            return Result.Success();
        }
    }
}
