using System.Collections.Concurrent;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using YAF.Application;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Application.Errors;
using YAF.Application.Jobs;
using YAF.Application.Pipeline;
using YAF.Application.Registration;
using YAF.Application.UnitOfWork;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Infrastructure.Jobs;
using YAF.Testing;

namespace Infrastructure.Tests.Jobs.Fixtures;

// A host of the execution's tests (plan 0032, T22): AddYafApplication with the handlers of this assembly and the default pipeline, AddYafJobs
// with the probe job, the in-memory job store and a unit of work shared by every scope that counts commits and rollbacks and records the
// rows' states at each commit.
internal sealed class JobHost : IDisposable
{
    public const string Holder = "job-runner:default:tests";

    public static readonly TimeSpan ClaimDuration = TimeSpan.FromMinutes(5);

    private readonly IHost _host;

    public JobHost()
    {
        Store = new InMemoryJobStore(Clock.TimeProvider);
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Production });
        builder.Services.AddLogging().AddMetrics().AddSingleton(Clock.TimeProvider).AddSingleton<IJobStore>(Store).AddSingleton(Runs)
            .AddScoped<IUnitOfWork>(_ => new CommitRecorder(UnitOfWork, Store, CommittedStates))
            .AddSingleton(JobHandlerRegistration.Create<Probe, ProbeHandler<Probe>>())
            .AddScoped(provider => new ProbeHandler<Probe>(Runs, provider.GetRequiredService<IExecutionContextAccessor>(), provider.GetRequiredService<IDispatcher>()))
            .AddScoped<IRequestHandler<CancelOwnTicket, Result>>(_ => new CancelOwnTicketHandler())
            .AddYafApplication(application => application.AddHandlersFrom<JobHost>().UsePipeline(pipeline => pipeline.UseDefaults()));
        builder.AddYafJobs(_ => { });
        _host = builder.Build();
    }

    public TestClock Clock { get; } = new();

    public InMemoryJobStore Store { get; }

    public FakeUnitOfWork UnitOfWork { get; } = new();

    public JobRuns Runs { get; } = new();

    // The states of the store's rows when each unit of work committed.
    public List<IReadOnlyList<JobStatus>> CommittedStates { get; } = [];

    public IServiceProvider Services => _host.Services;

    // Adds the row and claims it as the runner would.
    public async Task<StoredJob> ClaimAsync(StoredJob row, CancellationToken ct)
    {
        Store.TryAdd(row);
        return await ClaimAgainAsync(row.Queue, ct).ConfigureAwait(false);
    }

    public async Task<StoredJob> ClaimAgainAsync(string queue, CancellationToken ct) =>
        (await Store.ClaimAsync(new JobClaim(Holder, queue, 1, ClaimDuration), ct).ConfigureAwait(false)).Single();

    public ValueTask<JobOutcome> RunAsync(StoredJob job, CancellationToken ct) =>
        ActivatorUtilities.CreateInstance<JobExecution>(_host.Services).RunAsync(job, ct);

    public void Dispose() => _host.Dispose();

    private sealed class CommitRecorder(FakeUnitOfWork inner, InMemoryJobStore store, List<IReadOnlyList<JobStatus>> committed) : IUnitOfWork
    {
        public async ValueTask<TResult> ExecuteAsync<TResult>(Func<CancellationToken, ValueTask<TResult>> work, CancellationToken ct)
            where TResult : IResult
        {
            var result = await inner.ExecuteAsync(work, ct).ConfigureAwait(false);
            if (result.IsSuccess)
            {
                committed.Add([.. store.Rows.Select(row => row.Status)]);
            }

            return result;
        }
    }
}

internal sealed record JobRun(IExecutionContext Context, JobContext Job);

internal sealed class JobRuns
{
    private readonly ConcurrentQueue<JobRun> _runs = new();

    public IReadOnlyList<JobRun> All => [.. _runs];

    // Completes when a handler has started.
    public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void Add(IExecutionContext context, JobContext job)
    {
        _runs.Enqueue(new JobRun(context, job));
        Started.TrySetResult();
    }
}

[Job("tests.probe")]
internal sealed record Probe(string Action) : IJob;

[JsonSerializable(typeof(Probe))]
internal sealed partial class ProbeJobsContext : JsonSerializerContext;

// Generic, so that the generated registry of this assembly does not list it (see SampleJobs); the host lists it for Probe. It records the
// context it ran in and does what the probe's action says; the row's timeout is to win over this type's.
[Timeout(60)]
internal sealed class ProbeHandler<TJob>(JobRuns runs, IExecutionContextAccessor accessor, IDispatcher dispatcher) : IJobHandler<TJob>
    where TJob : IJob
{
    public async ValueTask<Result> HandleAsync(TJob job, JobContext context, CancellationToken ct)
    {
        runs.Add(accessor.Current, context);
        switch ((job as Probe)?.Action)
        {
            case "fail":
                return Result.Failure(ApplicationErrors.ConcurrencyConflict.ToError());
            case "retry":
                return JobErrors.Retry(TimeSpan.FromMinutes(5));
            case "abandon":
                return JobErrors.Abandon.ToError();
            case "wait":
                await Task.Delay(Timeout.InfiniteTimeSpan, ct).ConfigureAwait(false);
                return Result.Success();
            case "dispatch":
                return await dispatcher.SendAsync(new CancelOwnTicket(), ct).ConfigureAwait(false);
            default:
                return Result.Success();
        }
    }
}

// A request only a user may send, which a job's handler dispatches.
[UserScoped]
internal sealed record CancelOwnTicket : ICommand<Result>;

internal sealed class CancelOwnTicketHandler : IRequestHandler<CancelOwnTicket, Result>
{
    public ValueTask<Result> HandleAsync(CancelOwnTicket request, CancellationToken ct) => ValueTask.FromResult(Result.Success());
}
