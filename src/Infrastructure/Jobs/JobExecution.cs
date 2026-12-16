using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Context;
using YAF.Application.Errors;
using YAF.Application.Jobs;
using YAF.Application.Pipeline;
using YAF.Core.Results;

namespace YAF.Infrastructure.Jobs;

// Runs one claimed job (07 §1, "who a job runs as", §1.1; 04 §6, §7; plan 0032, T22) in a DI scope of its own, whose execution context is
// built from the row: origin job, actor Principal.System("job:<name>"), never the user the row names; tenant, correlation id and initiator
// from the row, and the initiator grants nothing. The handler runs through the reduced pipeline of an entry point, within the row's timeout
// when it has one, else the handler's. A job with a tenant is completed in the handler's unit of work, so its completion commits with the
// handler's changes, and a completion that finds the claim lost fails that unit of work, so they roll back. A job without a tenant is left
// for the runner to complete after the commit (Q2). Every failure, an exception included, is returned as an outcome for the runner to
// settle (T25); only a cancellation of the runner's token passes. Each attempt is the span yaf.job {JobName} and is timed (T26); it runs
// without the runner's execution context, so the runner's log scope and span are neither in the job's records nor its parent.
internal sealed class JobExecution(IServiceScopeFactory scopes, JobRegistry registry, JobPayloadSerializer serializer, IMeterFactory meterFactory)
{
    public const string Origin = "job";

    private readonly JobsTelemetry _telemetry = new(meterFactory);

    public async ValueTask<JobOutcome> RunAsync(StoredJob job, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(job);
        Task<JobOutcome> run;
        using (ExecutionContext.SuppressFlow())
        {
            run = Task.Run(() => RunAttemptAsync(job, ct).AsTask(), CancellationToken.None);
        }

        return await run.ConfigureAwait(false);
    }

    private async ValueTask<JobOutcome> RunAttemptAsync(StoredJob job, CancellationToken ct)
    {
        var started = Stopwatch.GetTimestamp();
        using var activity = JobsTelemetry.StartJob(job);
        var outcome = await RunInScopeAsync(job, activity, ct).ConfigureAwait(false);
        _telemetry.Ran(job, Stopwatch.GetElapsedTime(started));
        return outcome;
    }

    private async ValueTask<JobOutcome> RunInScopeAsync(StoredJob job, Activity? activity, CancellationToken ct)
    {
        var scope = scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var provider = scope.ServiceProvider;
            var seed = new ExecutionContextSeed(job.Tenant, Principal.System($"job:{job.Name}"), job.Initiator, job.CorrelationId, Origin);
            using (provider.GetRequiredService<IExecutionContextScopeFactory>().Begin(seed))
            {
                try
                {
                    return await RunHandlerAsync(provider, job, activity, ct).ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is not OutOfMemoryException && !(exception is OperationCanceledException && ct.IsCancellationRequested))
                {
                    activity?.SetStatus(ActivityStatusCode.Error);
                    return JobOutcome.Failed(exception);
                }
            }
        }
    }

    private async ValueTask<JobOutcome> RunHandlerAsync(IServiceProvider provider, StoredJob job, Activity? activity, CancellationToken ct)
    {
        var entry = registry.TryFind(job.Name, out var found)
            ? found
            : throw new InvalidOperationException(
                $"No job type of this host is named {job.Name}: register its handler in AddYafJobs, or deploy the rename after its queue has drained.");
        var payload = (IJob)serializer.Read(provider.GetRequiredService<JobPayloadProtection>().Restore(job), entry.Type);
        var context = new JobContext(job.Id, job.Name, job.Queue, job.Attempts + 1);
        var lost = false;
        var result = await provider.GetRequiredService<EntryPointPipeline>().RunAsync(payload, entry.Handler.HandlerType, job.Timeout,
            async token =>
            {
                var handled = await entry.Handler.InvokeAsync(provider, payload, context, token).ConfigureAwait(false);
                lost = handled.IsSuccess && job.Tenant is not null && !provider.GetRequiredService<IJobStore>().Complete(job);
                return lost ? Result.Failure(ApplicationErrors.ConcurrencyConflict.ToError()) : handled;
            },
            ct).ConfigureAwait(false);
        if (result.Errors.Any(error => error.Kind is ErrorKind.Failure or ErrorKind.Unavailable && error.Code != JobErrors.RetryRequested.Code))
        {
            // 12 §4: a business failure, such as a conflict, leaves the status unset, and so does a job that asks to run again.
            activity?.SetStatus(ActivityStatusCode.Error);
        }

        return result.IsSuccess ? job.Tenant is null ? JobOutcome.Succeeded : JobOutcome.Completed
            : lost ? JobOutcome.ClaimLost
            : JobOutcome.Of(result.Errors);
    }
}
