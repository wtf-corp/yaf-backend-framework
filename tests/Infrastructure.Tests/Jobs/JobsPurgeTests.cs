using System.Collections.Concurrent;
using Infrastructure.Tests.Jobs.Fixtures;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using YAF.Application;
using YAF.Application.Context;
using YAF.Application.Jobs;
using YAF.Application.Registration;
using YAF.Application.Scheduling;
using YAF.Application.Security;
using YAF.Application.UnitOfWork;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Infrastructure.Health;
using YAF.Infrastructure.Jobs;
using YAF.Infrastructure.Jobs.Cron;
using YAF.Testing;

namespace Infrastructure.Tests.Jobs;

// 07 §1.1 (Jobs:Retention), §3 (yaf.jobs.purge); plan 0032, "Cron", Q7 and T31. Jobs:Retention is 5 days, not its default. A test runs one
// occurrence through the job execution, as the runner of queue cron does, or starts the host and lets the trigger look for one.
public sealed class JobsPurgeTests : IDisposable
{
    private const string Purge = "yaf.jobs.purge";
    private const string Other = "tests.other";

    private static readonly TimeSpan s_retention = TimeSpan.FromDays(5);
    private static readonly DateTimeOffset s_now = new(2026, 12, 16, 3, 15, 5, TimeSpan.Zero);

    private readonly TestClock _clock = new(s_now.AddDays(-100));
    private readonly InMemoryJobStore _jobs;
    private readonly InMemoryCronOccurrenceStore _occurrences;
    private readonly ConcurrentQueue<SecurityEvent> _events = new();
    private readonly ConcurrentQueue<PurgeCall> _purges = new();
    private readonly List<IHost> _hosts = [];

    public JobsPurgeTests()
    {
        _jobs = new InMemoryJobStore(_clock.TimeProvider);
        _occurrences = new InMemoryCronOccurrenceStore(_clock.TimeProvider);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _hosts.ForEach(host => host.Dispose());

    [Fact]
    public async Task SucceededAndFailedRowsOlderThanTheRetention_AreRemoved()
    {
        _clock.SetNow(s_now - s_retention - TimeSpan.FromSeconds(1));
        await SettledAsync(JobStatus.Succeeded);
        await SettledAsync(JobStatus.Failed);

        await RunPurgeAsync();

        _jobs.Rows.Should().BeEmpty();
    }

    [Fact]
    public async Task ParkedAndPendingRows_Stay()
    {
        _clock.SetNow(s_now - (s_retention * 10));
        await SettledAsync(JobStatus.Parked);
        await ClaimedAsync();
        _jobs.TryAdd(Row());

        await RunPurgeAsync();

        _jobs.Rows.Select(row => row.Status).Should().Equal(JobStatus.Parked, JobStatus.Running, JobStatus.Pending);
    }

    [Fact]
    public async Task YoungerRows_Stay()
    {
        _clock.SetNow(s_now - s_retention + TimeSpan.FromSeconds(1));
        await SettledAsync(JobStatus.Succeeded);
        await SettledAsync(JobStatus.Failed);

        await RunPurgeAsync();

        _jobs.Rows.Select(row => row.Status).Should().Equal(JobStatus.Succeeded, JobStatus.Failed);
    }

    [Fact]
    public async Task CronOccurrencesOlderThanTheRetention_AreRemoved()
    {
        Recorded(Other, s_now - s_retention - TimeSpan.FromSeconds(1));
        Recorded(Other, s_now - s_retention + TimeSpan.FromSeconds(1));
        Recorded(Other, s_now);

        await RunPurgeAsync();

        _occurrences.Occurrences.Select(occurrence => occurrence.ScheduledFor).Should().Equal(s_now - s_retention + TimeSpan.FromSeconds(1), s_now);
    }

    [Fact]
    public async Task LatestOccurrenceOfAJob_StaysWhateverItsAge()
    {
        Recorded(Other, s_now.AddDays(-400));
        Recorded(Other, s_now.AddDays(-365));
        Recorded("tests.weekly", s_now.AddDays(-7));

        await RunPurgeAsync();

        _occurrences.Occurrences.Select(occurrence => (occurrence.JobName, occurrence.ScheduledFor)).Should()
            .Equal((Other, s_now.AddDays(-365)), ("tests.weekly", s_now.AddDays(-7)));
    }

    // The clock moves on by a minute during each store's purge.
    [Fact]
    public async Task Purge_GivesBothStoresTheSameInstant()
    {
        await RunPurgeAsync();

        _purges.Select(purge => (purge.Store, purge.Before)).Should()
            .Equal((nameof(IJobStore), s_now - s_retention), (nameof(ICronOccurrenceStore), s_now - s_retention));
    }

    // Jobs:Retention allows a span longer than the time since the first instant.
    [Fact]
    public async Task RetentionLongerThanTheCalendar_RemovesNothing()
    {
        await SettledAsync(JobStatus.Succeeded);

        await RunPurgeAsync("10675199.00:00:00");

        _jobs.Rows.Should().ContainSingle();
    }

    // The persistence package's purges are transactions of their own, so they run in a scope without the cron job's unit of work.
    [Fact]
    public async Task Purge_RunsInsideAnElevationOfItsOwn()
    {
        await RunPurgeAsync();

        _purges.Should().HaveCount(2).And.OnlyContain(purge => purge.CrossTenant && !purge.InUnitOfWork && purge.Actor == $"cron:{Purge}");
        _events.Select(e => (e.Type, e.Reason)).Should()
            .Equal((SecurityEventTypes.ElevationStarted, Purge), (SecurityEventTypes.ElevationEnded, Purge));
    }

    [Fact]
    public void Schedule_IsAQuarterPastThreeByDefault()
    {
        var registry = Build().Services.GetRequiredService<CronRegistry>();

        registry.Jobs.Should().ContainSingle(job => job.Name == Purge).Which.DefaultSchedule.Should().Be("0 15 3 * * *");
    }

    // At 05:00:30 only an occurrence at 05:00 is within the catch-up window. The trigger passes the purge before the other cron job.
    [Fact]
    public async Task Schedule_CanBeChangedOrDisabledInConfiguration()
    {
        var five = new DateTimeOffset(2026, 12, 16, 5, 0, 0, TimeSpan.Zero);
        Recorded(Purge, five.AddDays(-1));
        Recorded(Other, five.AddDays(-1));
        _clock.SetNow(five.AddSeconds(30));

        using (var disabled = Build(new($"Cron:Jobs:{Purge}:Schedule", "0 0 5 * * *"), new($"Cron:Jobs:{Purge}:Enabled", "false")))
        {
            await disabled.StartAsync(Ct);
            await _occurrences.UntilAsync(store => store.Jobs.Count > 0, Ct);
            await disabled.StopAsync(Ct);
        }

        var whileDisabled = _occurrences.Jobs.Select(job => job.Name).ToList();
        await Build(new KeyValuePair<string, string?>($"Cron:Jobs:{Purge}", "0 0 5 * * *")).StartAsync(Ct);
        await _occurrences.UntilAsync(store => store.Jobs.Count == 2, Ct);

        whileDisabled.Should().Equal(Other);
        _occurrences.Occurrences.Should().ContainSingle(occurrence => occurrence.JobName == Purge && occurrence.JobId != null)
            .Which.ScheduledFor.Should().Be(five);
    }

    private static StoredJob Row() => new(
        JobId.From(Guid.CreateVersion7()), null, "tests.probe", "default", "{}", CorrelationId.New(), 3, DateTimeOffset.UnixEpoch);

    private void Recorded(string jobName, DateTimeOffset at) => _occurrences.Record(jobName, at, "triggered", at);

    private async Task<StoredJob> ClaimedAsync()
    {
        _jobs.TryAdd(Row());
        return (await _jobs.ClaimAsync(new JobClaim("job-runner:default:tests", "default", 1, TimeSpan.FromDays(100)), Ct).ConfigureAwait(false)).Single();
    }

    private async Task SettledAsync(JobStatus status)
    {
        var job = await ClaimedAsync().ConfigureAwait(false);
        var settled = status == JobStatus.Succeeded
            ? _jobs.Complete(job)
            : await _jobs.RecordFailureAsync(job, status, 1, _clock.Now, "tests.failed", Ct).ConfigureAwait(false);
        settled.Should().BeTrue();
    }

    // Runs the occurrence of 03:15 at s_now, as claimed from queue cron.
    private async Task RunPurgeAsync(string retention = "5.00:00:00")
    {
        _clock.SetNow(s_now);
        var job = new StoredJob(
            JobId.From(Guid.CreateVersion7()), null, Purge, "cron", "{\"scheduledFor\":\"2026-12-16T03:15:00.000Z\"}", CorrelationId.New(), 3, s_now);
        var host = Build(new KeyValuePair<string, string?>("Jobs:Retention", retention));

        var outcome = await host.Services.GetRequiredService<JobExecution>().RunAsync(job, Ct).ConfigureAwait(false);

        outcome.Should().Be(JobOutcome.Succeeded);
    }

    // A host with AddYafApplication and AddYafJobs, the test's clock and stores, which record each purge, and another cron job at 05:00.
    private IHost Build(params KeyValuePair<string, string?>[] settings)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Production });
        builder.Configuration.AddInMemoryCollection(settings);
        builder.Services.AddLogging().AddMetrics().AddSingleton(_clock.TimeProvider).AddSingleton<ISecurityEventRecorder>(new EventRecorder(_events))
            .AddSingleton<IHeartbeatRegistry>(new HeartbeatRegistry(_clock.TimeProvider))
            .AddScoped(_ => new OpenUnitOfWork()).AddScoped<IUnitOfWork>(provider => provider.GetRequiredService<OpenUnitOfWork>())
            .AddScoped<IJobStore>(provider => new WatchedJobStore(_jobs, before => Purged(provider, nameof(IJobStore), before)))
            .AddScoped<ICronOccurrenceStore>(
                provider => new WatchedOccurrenceStore(_occurrences, before => Purged(provider, nameof(ICronOccurrenceStore), before)))
            .AddYafApplication(application => application.UsePipeline(pipeline => pipeline.UseDefaults()));
        builder.AddYafJobs(_ => { });
        builder.Services.AddSingleton(CronJobRegistration.Create<OtherCronJob>(Other, "0 0 5 * * *"));
        var host = builder.Build();
        _hosts.Add(host);
        return host;
    }

    private void Purged(IServiceProvider scope, string store, DateTimeOffset before)
    {
        _purges.Enqueue(new PurgeCall(store, before, scope.GetRequiredService<ITenantScope>().IsCrossTenant,
            scope.GetRequiredService<OpenUnitOfWork>().IsOpen, scope.GetRequiredService<IExecutionContextAccessor>().Current.Actor.Name));
        _clock.Advance(TimeSpan.FromMinutes(1));
    }

    // What a store's purge was given, and the state of the scope the store belongs to.
    private sealed record PurgeCall(string Store, DateTimeOffset Before, bool CrossTenant, bool InUnitOfWork, string? Actor);

    private sealed class EventRecorder(ConcurrentQueue<SecurityEvent> events) : ISecurityEventRecorder
    {
        public void Record(SecurityEvent securityEvent) => events.Enqueue(securityEvent);
    }

    // The unit of work of one scope, which tells whether it is running.
    private sealed class OpenUnitOfWork : IUnitOfWork
    {
        public bool IsOpen { get; private set; }

        public async ValueTask<TResult> ExecuteAsync<TResult>(Func<CancellationToken, ValueTask<TResult>> work, CancellationToken ct)
            where TResult : IResult
        {
            ArgumentNullException.ThrowIfNull(work);
            IsOpen = true;
            var result = await work(ct).ConfigureAwait(false);
            IsOpen = false;
            return result;
        }
    }

    // Abstract, so that the generated registry of this assembly does not list it; no test runs it.
    private abstract class OtherCronJob : ICronJob
    {
        public abstract ValueTask<Result> ExecuteAsync(CronContext ctx, CancellationToken ct);
    }

    private sealed class WatchedOccurrenceStore(ICronOccurrenceStore inner, Action<DateTimeOffset> purged) : ICronOccurrenceStore
    {
        public ValueTask<DateTimeOffset?> LastAsync(string jobName, CancellationToken ct) => inner.LastAsync(jobName, ct);

        public ValueTask<bool> TryTriggerAsync(string jobName, DateTimeOffset scheduledFor, StoredJob job, CancellationToken ct) =>
            inner.TryTriggerAsync(jobName, scheduledFor, job, ct);

        public ValueTask RecordSkippedAsync(string jobName, IReadOnlyCollection<DateTimeOffset> scheduledFor, CancellationToken ct) =>
            inner.RecordSkippedAsync(jobName, scheduledFor, ct);

        public ValueTask<int> PurgeAsync(DateTimeOffset before, CancellationToken ct)
        {
            purged(before);
            return inner.PurgeAsync(before, ct);
        }
    }

    private sealed class WatchedJobStore(IJobStore inner, Action<DateTimeOffset> purged) : IJobStore
    {
        public bool TryAdd(StoredJob job) => inner.TryAdd(job);

        public ValueTask<IReadOnlyList<StoredJob>> ClaimAsync(JobClaim claim, CancellationToken ct) => inner.ClaimAsync(claim, ct);

        public bool Complete(StoredJob job) => inner.Complete(job);

        public ValueTask<bool> CompleteAsync(StoredJob job, CancellationToken ct) => inner.CompleteAsync(job, ct);

        public ValueTask<bool> RecordFailureAsync(
            StoredJob job, JobStatus status, int attempts, DateTimeOffset notBefore, string lastError, CancellationToken ct) =>
            inner.RecordFailureAsync(job, status, attempts, notBefore, lastError, ct);

        public ValueTask<bool> RescheduleAsync(StoredJob job, DateTimeOffset notBefore, CancellationToken ct) => inner.RescheduleAsync(job, notBefore, ct);

        public ValueTask ExtendClaimsAsync(IReadOnlyCollection<StoredJob> jobs, TimeSpan duration, CancellationToken ct) =>
            inner.ExtendClaimsAsync(jobs, duration, ct);

        public ValueTask ReleaseClaimsAsync(IReadOnlyCollection<StoredJob> jobs, CancellationToken ct) => inner.ReleaseClaimsAsync(jobs, ct);

        public ValueTask<JobBacklog> MeasureAsync(string queue, CancellationToken ct) => inner.MeasureAsync(queue, ct);

        public ValueTask<int> PurgeAsync(DateTimeOffset before, CancellationToken ct)
        {
            purged(before);
            return inner.PurgeAsync(before, ct);
        }
    }
}
