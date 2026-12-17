using Infrastructure.Tests.Jobs.Fixtures;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using YAF.Application;
using YAF.Application.Jobs;
using YAF.Application.Registration;
using YAF.Application.Security;
using YAF.Application.UnitOfWork;
using YAF.Core.Ids;
using YAF.Infrastructure.Health;
using YAF.Infrastructure.Jobs;
using YAF.Infrastructure.Jobs.Cron;
using YAF.Infrastructure.Jobs.Health;
using YAF.Testing;

namespace Infrastructure.Tests.Jobs;

// 12 §6 (readiness degraded, still 200, while jobs have parked items or the lag is above Jobs:LagThreshold; 2 s per check; no detail outside
// Development) and §9 item 4 (parked jobs degrade readiness); plan 0032, T27. The check reads what the runners last measured, so the tests let
// them measure by moving the clock past the poll interval. Time is the test's clock; nothing sleeps.
public sealed class JobsHealthTests : IDisposable
{
    private const string JobsCheck = "yaf.jobs";

    private static readonly TenantId s_tenant = TenantId.From(Guid.Parse("0193b2c4-0000-7000-8000-0000000000e1"));

    private readonly TestClock _clock = new(new DateTimeOffset(2026, 12, 16, 9, 0, 0, TimeSpan.Zero));
    private readonly JobRuns _runs = new();
    private readonly InMemoryJobStore _store;
    private IHost? _host;

    public JobsHealthTests() => _store = new InMemoryJobStore(_clock.TimeProvider);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _host?.Dispose();

    [Fact]
    public async Task ParkedJob_DegradesReadiness()
    {
        await StartAsync(Environments.Production, Row("fail", maxAttempts: 1)).ConfigureAwait(true);
        await UntilAsync(() => _store.Rows.Any(row => row.Status == JobStatus.Parked)).ConfigureAwait(true);

        _clock.Advance(TimeSpan.FromSeconds(2));

        (await StatusAsync(HealthStatus.Degraded).ConfigureAwait(true)).Status.Should().Be(HealthStatus.Degraded);
    }

    // With one slot, the waiting job holds it, so the job due 2 min ago stays pending, longer than the default threshold of 1 min.
    [Fact]
    public async Task LagAboveTheThreshold_Degrades()
    {
        await StartAsync(Environments.Production, Row("wait", _clock.Now - TimeSpan.FromMinutes(3)), Row("ok", _clock.Now - TimeSpan.FromMinutes(2)))
            .ConfigureAwait(true);
        await _runs.Started.Task.WaitAsync(Ct).ConfigureAwait(true);

        _clock.Advance(TimeSpan.FromSeconds(2));

        var entry = await StatusAsync(HealthStatus.Degraded).ConfigureAwait(true);
        (entry.Status, _store.Rows.Any(row => row.Status == JobStatus.Parked)).Should().Be((HealthStatus.Degraded, false));
    }

    // As above, but the clock stops when the job due 50 s ago has waited exactly the threshold of 1 min: a lag equal to it stays healthy.
    [Fact]
    public async Task LagWithinTheThreshold_StaysHealthy()
    {
        var wait = Row("wait", _clock.Now - TimeSpan.FromMinutes(3));
        var due = Row("ok", _clock.Now - TimeSpan.FromSeconds(50));
        await StartAsync(Environments.Production, wait, due).ConfigureAwait(true);
        await _runs.Started.Task.WaitAsync(Ct).ConfigureAwait(true);

        _clock.Advance(due.NotBefore + TimeSpan.FromMinutes(1) - _clock.Now);
        var monitor = _host!.Services.GetRequiredService<JobsBacklogMonitor>();
        await UntilAsync(() => monitor.Last.Any(backlog => backlog.OldestDueAt == due.NotBefore)).ConfigureAwait(true);

        (await EntryAsync().ConfigureAwait(true)).Status.Should().Be(HealthStatus.Healthy);
    }

    // The job is parked, but the clock has not moved past the poll interval, so no runner has measured it yet.
    [Fact]
    public async Task BeforeTheFirstMeasurement_IsHealthy()
    {
        await StartAsync(Environments.Production, Row("fail", maxAttempts: 1)).ConfigureAwait(true);
        await UntilAsync(() => _store.Rows.Any(row => row.Status == JobStatus.Parked)).ConfigureAwait(true);

        (await EntryAsync().ConfigureAwait(true)).Status.Should().Be(HealthStatus.Healthy);
    }

    [Theory]
    [InlineData("Production", false)]
    [InlineData("Development", true)]
    public async Task Description_IsEmptyOutsideDevelopment(string environment, bool described)
    {
        await StartAsync(environment, Row("fail", maxAttempts: 1)).ConfigureAwait(true);
        await UntilAsync(() => _store.Rows.Any(row => row.Status == JobStatus.Parked)).ConfigureAwait(true);

        _clock.Advance(TimeSpan.FromSeconds(2));

        var entry = await StatusAsync(HealthStatus.Degraded).ConfigureAwait(true);
        (entry.Description is not null, entry.Exception, entry.Data.Count).Should().Be((described, null, 0));
    }

    [Fact]
    public async Task Check_IsOfReadinessWithATimeoutOfTwoSeconds()
    {
        await StartAsync(Environments.Production).ConfigureAwait(true);

        var registration = _host!.Services.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value.Registrations
            .Should().ContainSingle(registration => registration.Name == JobsCheck).Subject;

        (registration.Timeout, string.Join(',', registration.Tags)).Should().Be((TimeSpan.FromSeconds(2), YafHealthTags.Ready));
    }

    private async Task<HealthReportEntry> EntryAsync() =>
        (await _host!.Services.GetRequiredService<HealthCheckService>().CheckHealthAsync(registration => registration.Name == JobsCheck, Ct)
            .ConfigureAwait(false)).Entries[JobsCheck];

    // Asks the check until it reports the status, for at most 10 s, since the runner measures on its own task; returns the last entry.
    private async Task<HealthReportEntry> StatusAsync(HealthStatus status)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        limit.CancelAfter(TimeSpan.FromSeconds(10));
        var entry = await EntryAsync().ConfigureAwait(false);
        while (entry.Status != status)
        {
            await Task.Yield();
            limit.Token.ThrowIfCancellationRequested();
            entry = await EntryAsync().ConfigureAwait(false);
        }

        return entry;
    }

    // Waits until the condition holds, for at most 10 s.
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

    // A row of the probe job of the default queue, whose action says what the handler does; ids increase.
    private StoredJob Row(string action, DateTimeOffset? createdAt = null, int maxAttempts = 3)
    {
        _clock.Advance(TimeSpan.FromMilliseconds(1));
        return new StoredJob(JobId.From(Guid.CreateVersion7(_clock.Now)), s_tenant, "tests.probe", "default",
            new JobPayloadSerializer().Write(new Probe(action), "tests.probe"), CorrelationId.New(), maxAttempts, createdAt ?? _clock.Now);
    }

    // A host with one slot on the default queue and the in-memory store holding the rows, in the environment the test names.
    private async Task StartAsync(string environment, params StoredJob[] rows)
    {
        foreach (var row in rows)
        {
            _store.TryAdd(row);
        }

        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = environment });
        builder.Services.AddLogging().AddMetrics().AddSingleton(_clock.TimeProvider).AddSingleton<ISecurityEventRecorder>(new NoRecorder())
            .AddSingleton<IHeartbeatRegistry>(new HeartbeatRegistry(_clock.TimeProvider))
            .AddScoped<IUnitOfWork>(_ => new FakeUnitOfWork())
            .AddSingleton<IJobStore>(_store)
            .AddSingleton<ICronOccurrenceStore>(new InMemoryCronOccurrenceStore(_clock.TimeProvider))
            .AddSingleton(JobHandlerRegistration.Create<Probe, ProbeHandler<Probe>>())
            .AddScoped(provider => ActivatorUtilities.CreateInstance<ProbeHandler<Probe>>(provider, _runs))
            .Configure<JobsOptions>(options => options.Queues["default"].MaxConcurrency = 1)
            .AddYafApplication(application => application.UsePipeline(pipeline => pipeline.UseDefaults()));
        builder.AddYafJobs(_ => { });
        _host = builder.Build();
        await _host.StartAsync(Ct).ConfigureAwait(false);
    }

    private sealed class NoRecorder : ISecurityEventRecorder
    {
        public void Record(SecurityEvent securityEvent)
        {
        }
    }
}
