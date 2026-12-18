using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using Infrastructure.Tests.Jobs.Fixtures;
using Microsoft.Extensions.Compliance.Classification;
using Microsoft.Extensions.Compliance.Redaction;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using YAF.Application;
using YAF.Application.Context;
using YAF.Application.Errors;
using YAF.Application.Jobs;
using YAF.Application.Registration;
using YAF.Application.Security;
using YAF.Application.Telemetry;
using YAF.Application.UnitOfWork;
using YAF.Core.Classification;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Infrastructure.Health;
using YAF.Infrastructure.Jobs;
using YAF.Infrastructure.Jobs.Cron;
using YAF.Testing;

namespace Infrastructure.Tests.Jobs;

// 12 §4 (row "Job execution": span yaf.job {JobName} of source YAF.Infrastructure.Jobs with yaf.job.attempt, linked to the scheduling trace;
// errors), §1 (yaf.correlation_id on spans), §5 (yaf.jobs.* by queue and job name), §2 rule 6 and §9 items 1–3, the job part (a job's log
// scope: the system principal and the pseudonymised initiator; no value of the payload or clear user id in any attribute or record); plan
// 0032, T26. Each job runs through the hosted runner; time is the test's clock and moves only when a test moves it.
public sealed partial class JobTelemetryTests : IDisposable
{
    private const string Scheduling = "00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-01";
    private const string Secret = "attendee-0001@example.test";

    private static readonly TenantId s_tenant = TenantId.From(Guid.Parse("0193b2c4-0000-7000-8000-0000000000d1"));
    private static readonly UserId s_user = UserId.From(Guid.Parse("0193b2c4-0000-7000-8000-0000000000d2"));

    private readonly TestClock _clock = new(new DateTimeOffset(2026, 12, 16, 9, 0, 0, TimeSpan.Zero));
    private readonly ConcurrentQueue<string> _runs = new();
    private readonly InMemoryJobStore _store;
    private readonly SpanCapture _spans = new();
    private IRedactorProvider _redactors = new PseudonymisingRedactorProvider();
    private IJobStore? _jobStore;
    private bool _logOnDisposal;
    private IHost? _host;

    public JobTelemetryTests() => _store = new InMemoryJobStore(_clock.TimeProvider);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private FakeLogCollector Logs => _host!.Services.GetFakeLogCollector();

    public void Dispose()
    {
        _host?.Dispose();
        _spans.Dispose();
    }

    [Fact]
    public async Task Run_IsASpanLinkedToTheSchedulingTrace()
    {
        var row = Row("ok") with { TraceParent = Scheduling };
        await Build(row).StartAsync(Ct);

        var span = await SpanAsync(row);

        var scheduling = ActivityContext.Parse(Scheduling, null);
        (span.Source.Name, span.DisplayName, span.Kind).Should().Be((TelemetryCatalog.InfrastructureJobsSource, "yaf.job tests.probe", ActivityKind.Internal));
        span.Links.Select(link => (link.Context.TraceId, link.Context.SpanId)).Should().Equal((scheduling.TraceId, scheduling.SpanId));
        span.TraceId.Should().NotBe(scheduling.TraceId);
    }

    // A Failure result or an exception marks the span failed (12 §4); a conflict, like any business failure, leaves its status unset.
    [Fact]
    public async Task Span_CarriesAttemptAndCorrelationId()
    {
        var row = Row("ok") with { Attempts = 1 };
        var thrown = Row("throw", maxAttempts: 1);
        var conflict = Row("fail", maxAttempts: 1);
        await Build(row, thrown, conflict).StartAsync(Ct);

        var span = await SpanAsync(row);

        span.TagObjects.Should().BeEquivalentTo(new Dictionary<string, object?>
        {
            ["yaf.job.attempt"] = 2,
            ["yaf.correlation_id"] = row.CorrelationId.ToString(),
        });
        ((await SpanAsync(thrown)).Status, (await SpanAsync(conflict)).Status).Should().Be((ActivityStatusCode.Error, ActivityStatusCode.Unset));
    }

    // 12 §1, §3: the correlation id is Internal and is set through YafActivity, so a host's redactor for Internal applies to it.
    [Fact]
    public async Task CorrelationId_PassesTheRedactionPolicy()
    {
        _redactors = new PseudonymisingRedactorProvider(redactInternal: true);
        var row = Row("ok");
        await Build(row).StartAsync(Ct);

        var span = await SpanAsync(row);

        span.GetTagItem("yaf.correlation_id").Should().Be(Redacted(row.CorrelationId.ToString()));
    }

    // 12 §4: a Failure or Unavailable result marks the span failed; a job that asks to run again leaves its status unset.
    [Fact]
    public async Task FailureResult_MarksTheSpanError()
    {
        var abandoned = Row("abandon", maxAttempts: 1);
        var unavailable = Row("unavailable", maxAttempts: 1);
        var retried = Row("retry", maxAttempts: 1);
        await Build(abandoned, unavailable, retried).StartAsync(Ct);

        var statuses = ((await SpanAsync(abandoned)).Status, (await SpanAsync(unavailable)).Status, (await SpanAsync(retried)).Status);

        statuses.Should().Be((ActivityStatusCode.Error, ActivityStatusCode.Error, ActivityStatusCode.Unset));
    }

    // An exception marks the span failed also when the job has attempts left and runs again; each attempt is a span of its own.
    [Fact]
    public async Task RetryException_MarksTheSpanError()
    {
        var row = Row("throw", maxAttempts: 3);
        await Build(row).StartAsync(Ct);

        await UntilAsync(() => _spans.Of(row).Count > 0);

        _spans.Of(row).Should().OnlyContain(span => span.Status == ActivityStatusCode.Error);
    }

    // The handler succeeds and its scope fails as it is disposed, outside the handler's call: the span is failed and the attempt timed.
    [Fact]
    public async Task ExceptionOutsideTheInnerTry_SetsTheStatusAndTheDuration()
    {
        var row = Row("break-scope", maxAttempts: 1);
        Build(row);
        using var duration = Collect<double>(TelemetryCatalog.JobsDurationMetric);
        await _host!.StartAsync(Ct);

        var span = await SpanAsync(row);

        (span.Status, duration.GetMeasurementSnapshot().Count).Should().Be((ActivityStatusCode.Error, 1));
    }

    // The first measurement of queue default throws: 5017 names the exception's type, not its message, and the next interval measures again.
    [Fact]
    public async Task FailedMeasurement_IsLoggedByTypeAndMeasuredAgain()
    {
        _jobStore = new FailingFirstMeasurement(_store);
        Build();
        using var pending = Collect<long>(TelemetryCatalog.JobsPendingMetric);
        await _host!.StartAsync(Ct);

        await UntilAsync(() =>
        {
            _clock.Advance(TimeSpan.FromSeconds(2));
            pending.RecordObservableInstruments();
            return pending.GetMeasurementSnapshot().Any(m => (string?)m.Tags["queue"] == "default");
        });

        var failure = Logs.GetSnapshot().Should().ContainSingle(record => record.Id.Id == TelemetryCatalog.JobRunnerFailed).Subject;
        (failure.GetStructuredStateValue("Queue"), failure.GetStructuredStateValue("ExceptionType"))
            .Should().Be(("default", typeof(InvalidOperationException).ToString()));
        LogAssert.ContainsNo(Logs, Secret);
    }

    [Fact]
    public async Task Duration_IsRecordedByQueueAndJobName()
    {
        Build(Row("ok"), Row("fail"));
        using var duration = Collect<double>(TelemetryCatalog.JobsDurationMetric);

        await _host!.StartAsync(Ct);

        await UntilAsync(() => duration.GetMeasurementSnapshot().Count == 2);
        duration.GetMeasurementSnapshot().Should().OnlyContain(m => m.Value >= 0 && m.Tags.Count == 2
            && (string?)m.Tags["queue"] == "default" && (string?)m.Tags["job_name"] == "tests.probe");
    }

    // A failed attempt is counted when the job returns to pending and when it is parked; a parked job once.
    [Fact]
    public async Task FailedAndParked_AreCounted()
    {
        Build(Row("fail", maxAttempts: 1), Row("fail", maxAttempts: 3));
        using var failed = Collect<long>(TelemetryCatalog.JobsFailedMetric);
        using var parked = Collect<long>(TelemetryCatalog.JobsParkedMetric);

        await _host!.StartAsync(Ct);

        await UntilAsync(() => failed.GetMeasurementSnapshot().Count == 2 && parked.GetMeasurementSnapshot().Count == 1);
        failed.GetMeasurementSnapshot().Concat(parked.GetMeasurementSnapshot()).Should().OnlyContain(m => m.Value == 1 && m.Tags.Count == 2
            && (string?)m.Tags["queue"] == "default" && (string?)m.Tags["job_name"] == "tests.probe");
    }

    // With one slot, the waiting job holds it, so the job due 30 s ago stays pending; the queue is measured after the poll interval.
    [Fact]
    public async Task PendingAndLag_AreMeasuredAfterACycle()
    {
        var due = Row("ok", createdAt: _clock.Now - TimeSpan.FromSeconds(30));
        Build(Row("wait", createdAt: _clock.Now - TimeSpan.FromMinutes(1)), due);
        using var pending = Collect<long>(TelemetryCatalog.JobsPendingMetric);
        using var lag = Collect<double>(TelemetryCatalog.JobsLagMetric);
        await _host!.StartAsync(Ct);

        var measured = await MeasuredLagAsync(pending, lag);

        measured.Should().BeApproximately((_clock.Now - due.NotBefore).TotalSeconds, 0.001);
        pending.GetMeasurementSnapshot().Should().OnlyContain(m => m.Tags.Count == 1);
    }

    // Work that arrives while every slot stays taken is measured all the same, although no claim runs.
    [Fact]
    public async Task Gauges_RiseWhileEverySlotIsTaken()
    {
        Build(Row("wait"));
        using var pending = Collect<long>(TelemetryCatalog.JobsPendingMetric);
        using var lag = Collect<double>(TelemetryCatalog.JobsLagMetric);
        await _host!.StartAsync(Ct);
        await UntilAsync(() => _runs.Contains("wait"));
        var due = Row("ok");
        _store.TryAdd(due);

        var measured = await MeasuredLagAsync(pending, lag);

        measured.Should().BeApproximately((_clock.Now - due.NotBefore).TotalSeconds, 0.001).And.BePositive();
    }

    [Fact]
    public async Task LogScope_HoldsTheSystemPrincipalAndThePseudonymisedInitiator()
    {
        var row = Row("ok");
        await Build(row).StartAsync(Ct);

        await UntilAsync(() => Logs.GetSnapshot().Any(record => record.Id.Id == 9301));

        var record = Logs.GetSnapshot().Single(record => record.Id.Id == 9301);
        var scope = record.Scopes.OfType<IReadOnlyList<KeyValuePair<string, object?>>>().Should().ContainSingle().Subject.ToDictionary();
        scope["yaf.principal"].Should().Be("system:job:tests.probe");
        scope["yaf.initiator"].Should().Be($"user:{Pseudonym(s_user.ToString())}");
        (scope["yaf.tenant_id"], scope["yaf.correlation_id"], scope["yaf.origin"]).Should()
            .Be((s_tenant.ToString(), row.CorrelationId.ToString(), "job"));
    }

    // 12 §1, §2 rule 6: a service the job's scope disposes, such as a DbContext and its connection, logs within the job's log scope.
    [Fact]
    public async Task RecordWrittenWhileTheScopeDisposes_HoldsTheCorrelationScope()
    {
        _logOnDisposal = true;
        var row = Row("ok");
        await Build(row).StartAsync(Ct);

        await UntilAsync(() => Logs.GetSnapshot().Any(record => record.Id.Id == 9302));

        var record = Logs.GetSnapshot().Single(record => record.Id.Id == 9302);
        var scope = record.Scopes.OfType<IReadOnlyList<KeyValuePair<string, object?>>>().Should().ContainSingle().Subject.ToDictionary();
        (scope["yaf.tenant_id"], scope["yaf.correlation_id"], scope["yaf.origin"]).Should()
            .Be((s_tenant.ToString(), row.CorrelationId.ToString(), "job"));
    }

    // The payload holds a value; the handler fails with it, throws it and the job is parked: no span attribute, measurement or log record
    // holds it or the clear user id.
    [Fact]
    public async Task NoPayloadValue_IsInAnyAttributeOrRecord()
    {
        var failing = Row($"fail {Secret}", maxAttempts: 1);
        var throwing = Row($"throw {Secret}", maxAttempts: 1);
        Build(failing, throwing);
        using var failed = Collect<long>(TelemetryCatalog.JobsFailedMetric);

        await _host!.StartAsync(Ct);

        await UntilAsync(() => Logs.GetSnapshot().Count(record => record.Id.Id == TelemetryCatalog.JobParked) == 2);

        var values = (await SpanAsync(failing)).TagObjects.Concat((await SpanAsync(throwing)).TagObjects).Select(tag => tag.Value?.ToString())
            .Concat(failed.GetMeasurementSnapshot().SelectMany(m => m.Tags.Values).Select(value => value?.ToString()));
        values.Should().NotContain(value => value!.Contains(Secret, StringComparison.Ordinal) || value.Contains(s_user.ToString(), StringComparison.Ordinal));
        LogAssert.ContainsNo(Logs, Secret);
        LogAssert.ContainsNo(Logs, s_user.ToString());
    }

    private static string Pseudonym(string value) => $"p:{(uint)StringComparer.Ordinal.GetHashCode(value) % 100_000}";

    private static string Redacted(string value) => $"redacted:{value}";

    [LoggerMessage(EventId = 9301, Level = LogLevel.Information, Message = "The probe ran")]
    private static partial void Ran(ILogger logger);

    [LoggerMessage(EventId = 9302, Level = LogLevel.Information, Message = "The unit of work was disposed")]
    private static partial void Disposed(ILogger logger);

    // Once the waiting job holds the slot, moves the clock past the poll interval and waits for the measurement of queue default with one
    // pending job; returns its lag.
    private async Task<double> MeasuredLagAsync(MetricCollector<long> pending, MetricCollector<double> lag)
    {
        await UntilAsync(() => _runs.Contains("wait")).ConfigureAwait(false);
        _clock.Advance(TimeSpan.FromSeconds(2));
        await UntilAsync(() =>
        {
            pending.RecordObservableInstruments();
            return pending.GetMeasurementSnapshot().Any(m => (string?)m.Tags["queue"] == "default" && m.Value == 1);
        }).ConfigureAwait(false);
        lag.RecordObservableInstruments();
        return lag.GetMeasurementSnapshot().Last(m => (string?)m.Tags["queue"] == "default").Value;
    }

    private MetricCollector<T> Collect<T>(string instrument)
        where T : struct => new(_host!.Services.GetRequiredService<IMeterFactory>(), TelemetryCatalog.InfrastructureSource, instrument);

    private async Task<Activity> SpanAsync(StoredJob job)
    {
        await UntilAsync(() => _spans.Of(job).Count > 0).ConfigureAwait(false);
        return _spans.Of(job).Single();
    }

    // Waits until the condition holds; the runner works on its own tasks.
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

    // A row of the probe job of the default queue, scheduled by the user, whose action says what the handler does; ids increase.
    private StoredJob Row(string action, int maxAttempts = 3, DateTimeOffset? createdAt = null)
    {
        _clock.Advance(TimeSpan.FromMilliseconds(1));
        var row = new StoredJob(JobId.From(Guid.CreateVersion7(_clock.Now)), s_tenant, "tests.probe", "default",
            new JobPayloadSerializer().Write(new Probe(action), "tests.probe"), CorrelationId.New(), maxAttempts, createdAt ?? _clock.Now)
        {
            Initiator = new PrincipalRef(PrincipalKind.User, s_user),
        };
        _spans.Watch(row);
        return row;
    }

    // A host with one slot on the default queue, the in-memory store holding the rows, and a redactor that pseudonymises personal values.
    private IHost Build(params StoredJob[] rows)
    {
        foreach (var row in rows)
        {
            _store.TryAdd(row);
        }

        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Production });
        builder.Logging.AddFakeLogging();
        builder.Services.AddSingleton(_clock.TimeProvider).AddSingleton<ISecurityEventRecorder>(new Recorder())
            .AddSingleton(_redactors)
            .AddSingleton<IHeartbeatRegistry>(new HeartbeatRegistry(_clock.TimeProvider))
            .AddScoped<IUnitOfWork>(_ => new FakeUnitOfWork())
            .AddSingleton(_jobStore ?? _store)
            .AddSingleton<ICronOccurrenceStore>(new InMemoryCronOccurrenceStore(_clock.TimeProvider))
            .AddSingleton(JobHandlerRegistration.Create<Probe, TelemetryProbe<Probe>>())
            .AddScoped(provider => new TelemetryProbe<Probe>(_runs, provider.GetRequiredService<ILogger<JobTelemetryTests>>()))
            .Configure<JobsOptions>(options => options.Queues["default"].MaxConcurrency = 1)
            .AddYafApplication(application => application.UsePipeline(pipeline => pipeline.UseDefaults()));
        builder.AddYafJobs(_ => { });
        if (_logOnDisposal)
        {
            builder.Services.AddScoped<IUnitOfWork>(provider => new DisposalLoggingUnitOfWork(provider.GetRequiredService<ILogger<JobTelemetryTests>>()));
        }

        _host = builder.Build();
        return _host;
    }

    // The unit of work of the job's scope, which logs one record as the scope disposes it, after the handler's call.
    private sealed class DisposalLoggingUnitOfWork(ILogger logger) : IUnitOfWork, IAsyncDisposable
    {
        private readonly FakeUnitOfWork _inner = new();

        public ValueTask<TResult> ExecuteAsync<TResult>(Func<CancellationToken, ValueTask<TResult>> work, CancellationToken ct)
            where TResult : IResult => _inner.ExecuteAsync(work, ct);

        public ValueTask DisposeAsync()
        {
            Disposed(logger);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class Recorder : ISecurityEventRecorder
    {
        public void Record(SecurityEvent securityEvent)
        {
        }
    }

    // Generic, so that the generated registry of this assembly does not list it. It logs, then fails, throws, waits or succeeds as the first
    // word of its job's action says; on break-scope it succeeds and its disposal by the job's scope throws.
    private sealed class TelemetryProbe<TJob>(ConcurrentQueue<string> runs, ILogger logger) : IJobHandler<TJob>, IAsyncDisposable
        where TJob : IJob
    {
        private bool _breakScope;

        public ValueTask DisposeAsync() => _breakScope ? throw new InvalidOperationException(Secret) : ValueTask.CompletedTask;

        public async ValueTask<Result> HandleAsync(TJob job, JobContext context, CancellationToken ct)
        {
            var action = ((Probe)(object)job).Action;
            runs.Enqueue(action);
            Ran(logger);
            switch (action.Split(' ')[0])
            {
                case "fail":
                    return Result.Failure(ApplicationErrors.ConcurrencyConflict.ToError());
                case "abandon":
                    return Result.Failure(JobErrors.Abandon.ToError());
                case "unavailable":
                    return Result.Failure(ApplicationErrors.DependencyUnavailable.ToError());
                case "retry":
                    return JobErrors.Retry(TimeSpan.FromHours(1));
                case "throw":
                    throw new InvalidOperationException(action);
                case "break-scope":
                    _breakScope = true;
                    return Result.Success();
                case "wait":
                    await Task.Delay(Timeout.InfiniteTimeSpan, ct).ConfigureAwait(false);
                    return Result.Success();
                default:
                    return Result.Success();
            }
        }
    }

    // Collects the stopped spans of source YAF.Infrastructure.Jobs whose correlation id, clear or redacted, is one of this test's rows; the
    // source is static, so other tests' runners use it at the same time.
    private sealed class SpanCapture : IDisposable
    {
        private readonly HashSet<string> _ids = [];
        private readonly List<Activity> _stopped = [];
        private readonly ActivityListener _listener;

        public SpanCapture()
        {
            _listener = new ActivityListener
            {
                ShouldListenTo = source => source.Name == TelemetryCatalog.InfrastructureJobsSource,
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
                ActivityStopped = activity =>
                {
                    lock (_stopped)
                    {
                        if (_ids.Contains(activity.GetTagItem("yaf.correlation_id") as string ?? string.Empty))
                        {
                            _stopped.Add(activity);
                        }
                    }
                },
            };
            ActivitySource.AddActivityListener(_listener);
        }

        public void Watch(StoredJob job)
        {
            lock (_stopped)
            {
                _ids.Add(job.CorrelationId.ToString());
                _ids.Add(Redacted(job.CorrelationId.ToString()));
            }
        }

        public List<Activity> Of(StoredJob job)
        {
            lock (_stopped)
            {
                return [.. _stopped.Where(span => (string?)span.GetTagItem("yaf.correlation_id") is { } id
                    && (id == job.CorrelationId.ToString() || id == Redacted(job.CorrelationId.ToString())))];
            }
        }

        public void Dispose() => _listener.Dispose();
    }

    // Pseudonymises personal values; with redactInternal, also prefixes Internal values with "redacted:".
    private sealed class PseudonymisingRedactorProvider(bool redactInternal = false) : IRedactorProvider
    {
        private static readonly DataClassificationSet s_personal = new(YafTaxonomy.Personal);
        private static readonly DataClassificationSet s_internal = new(YafTaxonomy.Internal);

        public Redactor GetRedactor(DataClassificationSet classifications) =>
            s_personal.Equals(classifications) ? new PseudonymisingRedactor()
            : redactInternal && s_internal.Equals(classifications) ? new PrefixingRedactor()
            : NullRedactor.Instance;
    }

    private sealed class PrefixingRedactor : Redactor
    {
        public override int GetRedactedLength(ReadOnlySpan<char> input) => Redacted(input.ToString()).Length;

        public override int Redact(ReadOnlySpan<char> source, Span<char> destination)
        {
            var redacted = Redacted(source.ToString());
            redacted.AsSpan().CopyTo(destination);
            return redacted.Length;
        }
    }

    // The store, whose first measurement of queue default throws.
    private sealed class FailingFirstMeasurement(IJobStore inner) : IJobStore
    {
        private int _failed;

        public bool TryAdd(StoredJob job) => inner.TryAdd(job);

        public ValueTask<IReadOnlyList<StoredJob>> ClaimAsync(JobClaim claim, CancellationToken ct) => inner.ClaimAsync(claim, ct);

        public bool Complete(StoredJob job) => inner.Complete(job);

        public ValueTask<bool> CompleteAsync(StoredJob job, CancellationToken ct) => inner.CompleteAsync(job, ct);

        public ValueTask<bool> RecordFailureAsync(StoredJob job, JobStatus status, int attempts, DateTimeOffset notBefore, string lastError,
                                                  CancellationToken ct) =>
            inner.RecordFailureAsync(job, status, attempts, notBefore, lastError, ct);

        public ValueTask<bool> RescheduleAsync(StoredJob job, DateTimeOffset notBefore, CancellationToken ct) => inner.RescheduleAsync(job, notBefore, ct);

        public ValueTask ExtendClaimsAsync(IReadOnlyCollection<StoredJob> jobs, TimeSpan duration, CancellationToken ct) =>
            inner.ExtendClaimsAsync(jobs, duration, ct);

        public ValueTask ReleaseClaimsAsync(IReadOnlyCollection<StoredJob> jobs, CancellationToken ct) => inner.ReleaseClaimsAsync(jobs, ct);

        public ValueTask<JobBacklog> MeasureAsync(string queue, CancellationToken ct) =>
            queue == "default" && Interlocked.Exchange(ref _failed, 1) == 0 ? throw new InvalidOperationException(Secret) : inner.MeasureAsync(queue, ct);

        public ValueTask<int> PurgeAsync(DateTimeOffset before, CancellationToken ct) => inner.PurgeAsync(before, ct);
    }

    private sealed class PseudonymisingRedactor : Redactor
    {
        public override int GetRedactedLength(ReadOnlySpan<char> input) => Pseudonym(input.ToString()).Length;

        public override int Redact(ReadOnlySpan<char> source, Span<char> destination)
        {
            var pseudonym = Pseudonym(source.ToString());
            pseudonym.AsSpan().CopyTo(destination);
            return pseudonym.Length;
        }
    }
}
