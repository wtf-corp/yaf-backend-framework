using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using Infrastructure.Tests.Jobs.Fixtures;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using YAF.Application;
using YAF.Application.Registration;
using YAF.Application.Scheduling;
using YAF.Application.Telemetry;
using YAF.Application.UnitOfWork;
using YAF.Core.Results;
using YAF.Infrastructure.Health;
using YAF.Infrastructure.Jobs;
using YAF.Infrastructure.Jobs.Cron;
using YAF.Testing;

namespace Infrastructure.Tests.Jobs;

// 12 §4 (row "Cron trigger": span yaf.cron {JobName} of source YAF.Infrastructure.Jobs with yaf.cron.scheduled_for; errors), §1
// (yaf.correlation_id on spans), §5 (yaf.cron.triggered and yaf.cron.skipped by job name); plan 0032, T65. Time is the test's clock. At the
// first tick, 09:01:10, the cron job's last recorded occurrence is 08:15, so with a schedule of every 15 minutes 08:30 and 08:45 are skipped
// and 09:00 is triggered.
public sealed class CronTelemetryTests : IDisposable
{
    private const string Traced = "tests.traced";
    private const string Quarterly = "*/15 * * * *";

    private static readonly DateTimeOffset s_nine = new(2026, 12, 14, 9, 0, 0, TimeSpan.Zero);

    private readonly TestClock _clock = new(s_nine.AddSeconds(70));
    private readonly InMemoryCronOccurrenceStore _store;
    private readonly ConcurrentQueue<Activity> _spans = new();
    private readonly ActivityListener _listener;
    private IHost? _host;

    // The source is static, so other tests' triggers use it at the same time: only the spans of this class's cron job are kept.
    public CronTelemetryTests()
    {
        _store = new InMemoryCronOccurrenceStore(_clock.TimeProvider);
        _store.Record(Traced, s_nine.AddMinutes(-45), "triggered", s_nine.AddMinutes(-45));
        _listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == TelemetryCatalog.InfrastructureJobsSource,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity =>
            {
                if (activity.DisplayName == $"yaf.cron {Traced}")
                {
                    _spans.Enqueue(activity);
                }
            },
        };
        ActivitySource.AddActivityListener(_listener);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _host?.Dispose();
        _listener.Dispose();
    }

    // The host starts inside a span, which is not the parent of what the trigger does later. The job row carries the trigger's trace, to which
    // the job's own span is linked.
    [Fact]
    public async Task Trigger_IsASpanWithScheduledFor()
    {
        Build();
        using var startup = new Activity("startup");
        startup.Start();

        await _host!.StartAsync(Ct);
        await UntilAsync(() => !_spans.IsEmpty);

        var span = _spans.Single();
        var job = _store.Jobs.Single();
        (span.Source.Name, span.Kind, span.ParentId, span.Status).Should()
            .Be((TelemetryCatalog.InfrastructureJobsSource, ActivityKind.Internal, null, ActivityStatusCode.Unset));
        span.TagObjects.Should().BeEquivalentTo(new Dictionary<string, object?>
        {
            ["yaf.cron.scheduled_for"] = "2026-12-14T09:00:00.000Z",
            ["yaf.correlation_id"] = job.CorrelationId.ToString(),
        });
        job.TraceParent.Should().Be(span.Id);
    }

    [Fact]
    public async Task TriggerWhoseStoreFails_IsAFailedSpanAndNotCounted()
    {
        Build(beforeTrigger: _ => throw new InvalidOperationException("The store failed."));
        using var triggered = Collect(TelemetryCatalog.CronTriggeredMetric);

        await _host!.StartAsync(Ct);
        await UntilAsync(() => !_spans.IsEmpty);

        (_spans.First().Status, _spans.First().StatusDescription).Should().Be((ActivityStatusCode.Error, null));
        triggered.GetMeasurementSnapshot().Should().BeEmpty();
    }

    [Fact]
    public async Task TriggeredAndSkipped_AreCountedByJobName()
    {
        Build();
        using var triggered = Collect(TelemetryCatalog.CronTriggeredMetric);
        using var skipped = Collect(TelemetryCatalog.CronSkippedMetric);

        await _host!.StartAsync(Ct);
        await UntilAsync(() => triggered.GetMeasurementSnapshot().Count > 0 && skipped.GetMeasurementSnapshot().Count > 0);

        triggered.GetMeasurementSnapshot().Should().ContainSingle().Which.Value.Should().Be(1);
        skipped.GetMeasurementSnapshot().Should().ContainSingle().Which.Value.Should().Be(2);
        triggered.GetMeasurementSnapshot().Concat(skipped.GetMeasurementSnapshot()).Should()
            .OnlyContain(m => m.Tags.Count == 1 && (string?)m.Tags["job_name"] == Traced);
    }

    // Another instance records the occurrences after this one read the last: it has written the skipped ones too.
    [Fact]
    public async Task LosingInstance_CountsNothing()
    {
        Build(beforeSkip: () =>
        {
            _store.Record(Traced, s_nine.AddMinutes(-30), "skipped", _clock.Now);
            _store.Record(Traced, s_nine.AddMinutes(-15), "skipped", _clock.Now);
            _store.Record(Traced, s_nine, "triggered", _clock.Now);
            return Task.CompletedTask;
        });
        using var triggered = Collect(TelemetryCatalog.CronTriggeredMetric);
        using var skipped = Collect(TelemetryCatalog.CronSkippedMetric);

        await _host!.StartAsync(Ct);
        await _store.UntilAsync(store => store.Reads == 1, Ct);
        _clock.Advance(TimeSpan.FromSeconds(30));
        await _store.UntilAsync(store => store.Reads == 2, Ct);

        _store.Occurrences.Should().Contain(occurrence => occurrence.ScheduledFor == s_nine);
        _store.Jobs.Should().BeEmpty();
        triggered.GetMeasurementSnapshot().Concat(skipped.GetMeasurementSnapshot()).Should().BeEmpty();
    }

    // With a catch-up window of one minute 09:00 is skipped too. Both instances read the last occurrence before either records the skipped
    // ones, and the store writes each once: each instance counts what its store wrote.
    [Fact]
    public async Task TickWithSkipsOnly_CountsWhatTheStoreWrote()
    {
        var arrived = 0;
        var bothRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Func<Task> rendezvous = () =>
        {
            if (Interlocked.Increment(ref arrived) == 2)
            {
                bothRead.SetResult();
            }

            return bothRead.Task.WaitAsync(Ct);
        };
        KeyValuePair<string, string?>[] window = [new("Cron:CatchUpWindow", "00:01:00")];
        Build(beforeSkip: rendezvous, settings: window);
        using var other = NewHost(null, rendezvous, window);
        using var skipped = Collect(TelemetryCatalog.CronSkippedMetric);
        using var otherSkipped = Collect(TelemetryCatalog.CronSkippedMetric, other);
        using var triggered = Collect(TelemetryCatalog.CronTriggeredMetric);
        using var otherTriggered = Collect(TelemetryCatalog.CronTriggeredMetric, other);

        await _host!.StartAsync(Ct);
        await other.StartAsync(Ct);
        await _store.UntilAsync(store => store.Reads == 2, Ct);
        _clock.Advance(TimeSpan.FromSeconds(30));
        await _store.UntilAsync(store => store.Reads == 4, Ct);

        _store.Occurrences.Where(occurrence => occurrence.Status == "skipped").Should().HaveCount(3);
        skipped.GetMeasurementSnapshot().Concat(otherSkipped.GetMeasurementSnapshot()).Sum(m => m.Value).Should().Be(3);
        triggered.GetMeasurementSnapshot().Concat(otherTriggered.GetMeasurementSnapshot()).Should().BeEmpty();
    }

    // 150 hours later 602 occurrences are missed. The store writes the first 500 and fails on the call after: those written are counted and
    // logged (#1935 F1, #1936).
    [Fact]
    public async Task SkippedBatchesBeforeAFailure_AreCounted()
    {
        _clock.Advance(TimeSpan.FromHours(150));
        Build(store: new FailingAfterOneBatchStore(_store));
        using var skipped = Collect(TelemetryCatalog.CronSkippedMetric);
        var logs = _host!.Services.GetFakeLogCollector();

        await _host.StartAsync(Ct);
        await UntilAsync(() => logs.GetSnapshot().Any(record => record.Id.Id == TelemetryCatalog.CronTriggerFailed));

        skipped.GetMeasurementSnapshot().Sum(m => m.Value).Should().Be(500);
        logs.GetSnapshot().Should().ContainSingle(record => record.Id.Id == TelemetryCatalog.CronOccurrencesSkipped)
            .Which.GetStructuredStateValue("Count").Should().Be("500");
    }

    // The test hook of T37 triggers through the same tick; its second call at one instant first loses that instant to the first call.
    [Fact]
    public async Task TriggerOfTheTestHook_IsTracedAndCounted()
    {
        Build();
        using var triggered = Collect(TelemetryCatalog.CronTriggeredMetric);
        var trigger = _host!.Services.GetServices<IHostedService>().OfType<CronTrigger>().Single();

        await trigger.TriggerAsync(Traced, Ct);
        await trigger.TriggerAsync(Traced, Ct);

        triggered.GetMeasurementSnapshot().Select(m => m.Value).Should().Equal(1, 1);
        _spans.Select(span => span.GetTagItem("yaf.cron.scheduled_for")).Should()
            .Equal("2026-12-14T09:01:10.000Z", "2026-12-14T09:01:10.000Z", "2026-12-14T09:01:10.001Z");
    }

    [Fact]
    public async Task NoConfigurationValue_IsInAnyAttribute()
    {
        string[] configured = ["*/7 * * * *", "Europe/Warsaw", "00:59:00"];
        Build(settings: [new($"Cron:Jobs:{Traced}", configured[0]), new("Cron:TimeZone", configured[1]), new("Cron:CatchUpWindow", configured[2])]);
        using var triggered = Collect(TelemetryCatalog.CronTriggeredMetric);
        using var skipped = Collect(TelemetryCatalog.CronSkippedMetric);

        await _host!.StartAsync(Ct);
        await UntilAsync(() => !_spans.IsEmpty && skipped.GetMeasurementSnapshot().Count > 0);

        var values = _spans.Single().TagObjects.Select(tag => tag.Value?.ToString())
            .Concat(triggered.GetMeasurementSnapshot().Concat(skipped.GetMeasurementSnapshot())
                .SelectMany(m => m.Tags.Values).Select(value => value?.ToString()));
        values.Should().NotContain(value => configured.Any(setting => value!.Contains(setting, StringComparison.Ordinal)));
    }

    private MetricCollector<long> Collect(string instrument, IHost? host = null) =>
        new((host ?? _host!).Services.GetRequiredService<IMeterFactory>(), TelemetryCatalog.InfrastructureSource, instrument);

    // Waits until the condition holds; the trigger works on its own task.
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

    private void Build(Action<DateTimeOffset>? beforeTrigger = null, Func<Task>? beforeSkip = null, KeyValuePair<string, string?>[]? settings = null,
        ICronOccurrenceStore? store = null)
        => _host = NewHost(beforeTrigger, beforeSkip, settings, store);

    // A host whose only enabled cron job is the traced one, logging to a collector; beforeTrigger runs before the store records an occurrence as
    // triggered, beforeSkip before it records occurrences as skipped. A store given replaces both.
    private IHost NewHost(Action<DateTimeOffset>? beforeTrigger, Func<Task>? beforeSkip, KeyValuePair<string, string?>[]? settings,
        ICronOccurrenceStore? store = null)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Production });
        builder.Configuration.AddInMemoryCollection([new($"Cron:Jobs:{JobsPurge.Name}:Enabled", "false"), .. settings ?? []]);
        builder.Logging.AddFakeLogging();
        builder.Services.AddLogging().AddMetrics().AddSingleton(_clock.TimeProvider)
            .AddSingleton<IHeartbeatRegistry>(new HeartbeatRegistry(_clock.TimeProvider))
            .AddScoped<IUnitOfWork>(_ => new FakeUnitOfWork())
            .AddSingleton<IJobStore>(new InMemoryJobStore(_clock.TimeProvider))
            .AddSingleton(store ?? new InterceptedStore(_store, beforeTrigger, beforeSkip))
            .AddYafApplication(application => application.UsePipeline(pipeline => pipeline.UseDefaults()));
        builder.AddYafJobs(jobs => JobsRegistration.Cron(jobs.Services).Add(CronJobRegistration.Create<TracedCronJob>(Traced, Quarterly)));
        return builder.Build();
    }

    private sealed class InterceptedStore(InMemoryCronOccurrenceStore inner, Action<DateTimeOffset>? beforeTrigger, Func<Task>? beforeSkip)
        : ICronOccurrenceStore
    {
        public ValueTask<DateTimeOffset?> LastAsync(string jobName, CancellationToken ct) => inner.LastAsync(jobName, ct);

        public ValueTask<bool> TryTriggerAsync(string jobName, DateTimeOffset scheduledFor, StoredJob job, CancellationToken ct)
        {
            beforeTrigger?.Invoke(scheduledFor);
            return inner.TryTriggerAsync(jobName, scheduledFor, job, ct);
        }

        public async ValueTask<int> RecordSkippedAsync(string jobName, IReadOnlyCollection<DateTimeOffset> scheduledFor, CancellationToken ct)
        {
            if (beforeSkip is not null)
            {
                await beforeSkip().ConfigureAwait(false);
            }

            return await inner.RecordSkippedAsync(jobName, scheduledFor, ct).ConfigureAwait(false);
        }

        public ValueTask<int> PurgeAsync(DateTimeOffset before, CancellationToken ct) => inner.PurgeAsync(before, ct);
    }

    // Writes the first 500 occurrences it is given, as the first transaction of the persistence package's store does, and throws on the call
    // after, or within the first call when it was given more.
    private sealed class FailingAfterOneBatchStore(InMemoryCronOccurrenceStore inner) : ICronOccurrenceStore
    {
        private int _calls;

        public ValueTask<DateTimeOffset?> LastAsync(string jobName, CancellationToken ct) => inner.LastAsync(jobName, ct);

        public ValueTask<bool> TryTriggerAsync(string jobName, DateTimeOffset scheduledFor, StoredJob job, CancellationToken ct) =>
            inner.TryTriggerAsync(jobName, scheduledFor, job, ct);

        public async ValueTask<int> RecordSkippedAsync(string jobName, IReadOnlyCollection<DateTimeOffset> scheduledFor, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(scheduledFor);
            if (Interlocked.Increment(ref _calls) > 1)
            {
                throw new InvalidOperationException("The store failed.");
            }

            var written = await inner.RecordSkippedAsync(jobName, [.. scheduledFor.Take(500)], ct).ConfigureAwait(false);
            return scheduledFor.Count > 500 ? throw new InvalidOperationException("The store failed.") : written;
        }

        public ValueTask<int> PurgeAsync(DateTimeOffset before, CancellationToken ct) => inner.PurgeAsync(before, ct);
    }

    // Abstract, so that the generated registry of this assembly does not list it; the trigger never runs a cron job.
    private abstract class TracedCronJob : ICronJob
    {
        public abstract ValueTask<Result> ExecuteAsync(CronContext ctx, CancellationToken ct);
    }
}
