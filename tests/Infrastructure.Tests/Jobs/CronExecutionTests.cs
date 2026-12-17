using System.Collections.Concurrent;
using Infrastructure.Tests.Jobs.Fixtures;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using YAF.Application;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Application.Errors;
using YAF.Application.Jobs;
using YAF.Application.Registration;
using YAF.Application.Scheduling;
using YAF.Application.Telemetry;
using YAF.Application.UnitOfWork;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Infrastructure.Jobs;
using YAF.Testing;

namespace Infrastructure.Tests.Jobs;

// 07 §3 (a cron job runs without a tenant; the fan-out), §5 item 3; 04 §7 (the table, ForEachTenantAsync); 09 §4 item 8; plan 0032, Q5,
// "Who a job runs as" and T29. Each test runs one row of queue cron as the trigger writes it (T28) through the job execution.
public sealed class CronExecutionTests : IDisposable
{
    private const string Name = "tests.nightly";

    private static readonly TenantId s_first = TenantId.From(Guid.Parse("0193b2c4-0000-7000-8000-000000000001"));
    private static readonly TenantId s_second = TenantId.From(Guid.Parse("0193b2c4-0000-7000-8000-000000000002"));
    private static readonly TenantId s_third = TenantId.From(Guid.Parse("0193b2c4-0000-7000-8000-000000000003"));
    private static readonly CorrelationId s_correlation = CorrelationId.From(Guid.Parse("0193b2c4-2222-7000-8000-000000000004"));
    private static readonly DateTimeOffset s_occurrence = new(2026, 12, 14, 9, 1, 0, TimeSpan.Zero);

    private readonly TestClock _clock = new(new DateTimeOffset(2026, 12, 14, 9, 1, 5, TimeSpan.Zero));
    private readonly InMemoryJobStore _store;
    private readonly CronScript _script = new();
    private readonly ConcurrentQueue<UnitOfWorkRun> _unitsOfWork = new();
    private readonly ConcurrentDictionary<TenantId, bool> _conflicting = new();
    private readonly IHost _host;

    public CronExecutionTests()
    {
        _store = new InMemoryJobStore(_clock.TimeProvider);
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Production });
        builder.Logging.AddFakeLogging();
        builder.Services.AddLogging().AddMetrics().AddSingleton(_clock.TimeProvider).AddSingleton<IJobStore>(_store).AddSingleton(new JobRuns())
            .AddScoped<IUnitOfWork>(provider => new RecordingUnitOfWork(provider.GetRequiredService<IExecutionContextAccessor>(), _unitsOfWork, _conflicting))
            .AddSingleton(JobHandlerRegistration.Create<Probe, ProbeHandler<Probe>>())
            .AddScoped(provider => new ProbeHandler<Probe>(provider.GetRequiredService<JobRuns>(),
                provider.GetRequiredService<IExecutionContextAccessor>(), provider.GetRequiredService<IDispatcher>()))
            .AddScoped<IRequestHandler<CancelOwnTicket, Result>>(_ => new CancelOwnTicketHandler())
            .AddScoped(provider => new ScriptedCronJob<CronExecutionTests>(_script, provider.GetRequiredService<IExecutionContextAccessor>(), provider))
            .AddYafApplication(application => application.AddHandlersFrom<JobHost>().UsePipeline(pipeline => pipeline.UseDefaults()));
        builder.AddYafJobs(jobs => JobsRegistration.Cron(jobs.Services).Add(CronJobRegistration.Create<ScriptedCronJob<CronExecutionTests>>(Name, "0 * * * * *")));
        _host = builder.Build();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _host.Dispose();

    [Fact]
    public async Task CronJob_RunsAsItsSystemPrincipalWithoutATenant()
    {
        var outcome = await RunAsync();

        outcome.Kind.Should().Be(JobOutcomeKind.Succeeded);
        var context = _script.Contexts.Should().ContainSingle().Subject;
        (context.Actor.Kind, context.Actor.Name, context.Actor.UserId).Should().Be((PrincipalKind.System, $"cron:{Name}", (UserId?)null));
        (context.TenantId, context.Initiator, context.CorrelationId, context.Origin).Should()
            .Be(((TenantId?)null, (PrincipalRef?)null, s_correlation, "cron"));
    }

    [Fact]
    public async Task Context_CarriesNameAndScheduledFor()
    {
        await RunAsync();

        var cron = _script.Cron.Should().ContainSingle().Subject;
        (cron.Name, cron.ScheduledFor).Should().Be((Name, s_occurrence));
    }

    [Fact]
    public async Task ForEachTenant_RunsTheDelegateOncePerTenantInThatTenantsContext()
    {
        var called = new List<TenantId>();
        _script.Run = (cron, _, ct) => FanOutAsync(cron, [s_first, s_second], (tenant, _, _) =>
        {
            called.Add(tenant);
            return ValueTask.CompletedTask;
        }, ct);

        var outcome = await RunAsync();

        outcome.Kind.Should().Be(JobOutcomeKind.Succeeded);
        called.Should().Equal(s_first, s_second);
        TenantRuns().Select(run => (run.Context.TenantId, run.Context.Origin, run.Committed)).Should()
            .Equal(((TenantId?)s_first, "cron", true), ((TenantId?)s_second, "cron", true));
    }

    [Fact]
    public async Task ForEachTenant_SchedulesOneJobPerTenant()
    {
        _script.Run = (cron, _, ct) => FanOutAsync(cron, [s_first, s_second], (_, scheduler, _) =>
        {
            scheduler.Schedule(new Probe("ok"));
            return ValueTask.CompletedTask;
        }, ct);

        await RunAsync();

        _store.Rows.Where(row => row.Job.Queue == "default").Select(row => (row.Job.Tenant, row.Job.Name, row.Job.Initiator, row.Job.CorrelationId))
            .Should().Equal(((TenantId?)s_first, "tests.probe", (PrincipalRef?)null, s_correlation),
                ((TenantId?)s_second, "tests.probe", (PrincipalRef?)null, s_correlation));
    }

    [Fact]
    public async Task ForEachTenant_KeepsTheCronJobsPrincipal()
    {
        _script.Run = (cron, _, ct) => FanOutAsync(cron, [s_first, s_second], (_, _, _) => ValueTask.CompletedTask, ct);

        await RunAsync();

        TenantRuns().Select(run => (run.Context.Actor.Kind, run.Context.Actor.Name, run.Context.Initiator, run.Context.CorrelationId))
            .Should().AllBeEquivalentTo((PrincipalKind.System, $"cron:{Name}", (PrincipalRef?)null, s_correlation)).And.HaveCount(2);
    }

    // Each tenant has a unit of work of its own: the second fails and rolls back, the first and third commit; the cron job then fails, so it
    // is tried again.
    [Fact]
    public async Task FailingTenant_DoesNotRollBackTheOthers()
    {
        _script.Run = (cron, _, ct) => FanOutAsync(cron, [s_first, s_second, s_third], (tenant, scheduler, _) =>
        {
            scheduler.Schedule(new Probe("ok"));
            return tenant == s_second ? throw new InvalidOperationException("tenant fails") : ValueTask.CompletedTask;
        }, ct);

        var outcome = await RunAsync();

        (outcome.Kind, outcome.LastError).Should().Be((JobOutcomeKind.Failed, typeof(AggregateException).ToString()));
        TenantRuns().Select(run => (run.Context.TenantId, run.Committed)).Should()
            .Equal(((TenantId?)s_first, true), ((TenantId?)s_second, false), ((TenantId?)s_third, true));
    }

    // 12 §2 rule 3: each failing tenant is logged by the cron job's name, the tenant, the exception's type and the unit of work's error codes,
    // never by the exception's message.
    [Fact]
    public async Task TenantThatFails_IsLoggedByTenantTypeAndCodes()
    {
        _conflicting[s_first] = true;
        _script.Run = (cron, _, ct) => FanOutAsync(cron, [s_first, s_second, s_third], (tenant, _, _) =>
            tenant == s_second ? throw new InvalidOperationException("attendee-0001@example.test") : ValueTask.CompletedTask, ct);

        var outcome = await RunAsync();

        outcome.Kind.Should().Be(JobOutcomeKind.Failed);
        var records = _host.Services.GetFakeLogCollector().GetSnapshot().Where(record => record.Id.Id == TelemetryCatalog.JobFailed).ToList();
        records.Select(record => (record.Level, record.GetStructuredStateValue("JobName"), record.GetStructuredStateValue("TenantId"),
                record.GetStructuredStateValue("ExceptionType"), record.GetStructuredStateValue("ErrorCodes")))
            .Should().Equal((LogLevel.Warning, Name, s_first.ToString(), "none", ApplicationErrors.ConcurrencyConflict.Code),
                (LogLevel.Warning, Name, s_second.ToString(), typeof(InvalidOperationException).ToString(), "none"));
        records.Should().OnlyContain(record => record.Id.Name == nameof(TelemetryCatalog.JobFailed));
        records.Should().NotContain(record => record.Message.Contains("attendee-0001", StringComparison.Ordinal)
            || record.StructuredState!.Any(pair => (pair.Value ?? string.Empty).Contains("attendee-0001", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task EmptyTenantId_IsRefused()
    {
        var called = 0;
        _script.Run = (cron, _, ct) => FanOutAsync(cron, [s_first, TenantId.From(Guid.Empty)], (_, _, _) =>
        {
            called++;
            return ValueTask.CompletedTask;
        }, ct);

        var outcome = await RunAsync();

        (outcome.Kind, outcome.LastError).Should().Be((JobOutcomeKind.Failed, typeof(ArgumentException).ToString()));
        called.Should().Be(0);
        TenantRuns().Should().BeEmpty();
    }

    [Fact]
    public async Task UserScopedRequestDispatchedFromACronJob_IsRefused()
    {
        _script.Run = async (_, scope, ct) => await scope.GetRequiredService<IDispatcher>().SendAsync(new CancelOwnTicket(), ct).ConfigureAwait(false);

        var outcome = await RunAsync();

        (outcome.Kind, outcome.LastError).Should().Be((JobOutcomeKind.Failed, AuthorizationErrors.SystemActor.Code));
    }

    private static async ValueTask<Result> FanOutAsync(
        CronContext cron, IReadOnlyCollection<TenantId> tenants, Func<TenantId, IJobScheduler, CancellationToken, ValueTask> schedule, CancellationToken ct)
    {
        await cron.ForEachTenantAsync(tenants, schedule, ct).ConfigureAwait(false);
        return Result.Success();
    }

    // The units of work of the fan-out, without the cron job's own, which has no tenant.
    private List<UnitOfWorkRun> TenantRuns() => [.. _unitsOfWork.Where(run => run.Context.TenantId is not null)];

    // Adds the occurrence's row as the trigger writes it, claims it as the runner of queue cron would, and runs it.
    private async Task<JobOutcome> RunAsync()
    {
        _store.TryAdd(new StoredJob(JobId.From(Guid.CreateVersion7()), null, Name, "cron", "{\"scheduledFor\":\"2026-12-14T09:01:00.000Z\"}",
            s_correlation, 3, _clock.Now));
        var job = (await _store.ClaimAsync(new JobClaim("job-runner:cron:tests", "cron", 1, TimeSpan.FromMinutes(5)), Ct).ConfigureAwait(false)).Single();
        return await ActivatorUtilities.CreateInstance<JobExecution>(_host.Services).RunAsync(job, Ct).ConfigureAwait(false);
    }

    private sealed record UnitOfWorkRun(IExecutionContext Context, bool Committed);

    // A unit of work of one scope that records the scope's context and whether it would have committed; a failure or an exception rolls back.
    // For a tenant listed as conflicting it fails with core.concurrency.conflict, as a commit that lost a race does.
    private sealed class RecordingUnitOfWork(
        IExecutionContextAccessor accessor, ConcurrentQueue<UnitOfWorkRun> runs, ConcurrentDictionary<TenantId, bool> conflicting) : IUnitOfWork
    {
        public async ValueTask<TResult> ExecuteAsync<TResult>(Func<CancellationToken, ValueTask<TResult>> work, CancellationToken ct)
            where TResult : IResult
        {
            ArgumentNullException.ThrowIfNull(work);
            var committed = false;
            try
            {
                var result = await work(ct).ConfigureAwait(false);
                if (accessor.Current.TenantId is { } tenant && conflicting.ContainsKey(tenant))
                {
                    return ResultFactory.Failure<TResult>([ApplicationErrors.ConcurrencyConflict.ToError()]);
                }

                committed = result.IsSuccess;
                return result;
            }
            finally
            {
                runs.Enqueue(new UnitOfWorkRun(accessor.Current, committed));
            }
        }
    }

    // What the cron job does and what it saw: its execution context and its cron context.
    private sealed class CronScript
    {
        private readonly ConcurrentQueue<IExecutionContext> _contexts = new();
        private readonly ConcurrentQueue<CronContext> _cron = new();

        public Func<CronContext, IServiceProvider, CancellationToken, ValueTask<Result>> Run { get; set; } =
            (_, _, _) => ValueTask.FromResult(Result.Success());

        public IReadOnlyList<IExecutionContext> Contexts => [.. _contexts];

        public IReadOnlyList<CronContext> Cron => [.. _cron];

        public void Saw(IExecutionContext context, CronContext cron)
        {
            _contexts.Enqueue(context);
            _cron.Enqueue(cron);
        }
    }

    // Generic, so that the generated registry of this assembly does not list it; the host registers it under the name above.
    private sealed class ScriptedCronJob<TMarker>(CronScript script, IExecutionContextAccessor accessor, IServiceProvider scope) : ICronJob
        where TMarker : class
    {
        public ValueTask<Result> ExecuteAsync(CronContext ctx, CancellationToken ct)
        {
            script.Saw(accessor.Current, ctx);
            return script.Run(ctx, scope, ct);
        }
    }
}
