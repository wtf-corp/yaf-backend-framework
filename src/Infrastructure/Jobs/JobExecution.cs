using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Context;
using YAF.Application.Errors;
using YAF.Application.Jobs;
using YAF.Application.Pipeline;
using YAF.Application.Telemetry;
using YAF.Core.Results;
using YAF.Infrastructure.Jobs.Cron;

namespace YAF.Infrastructure.Jobs;

// Runs one claimed job (07 §1, "who a job runs as", §1.1; 04 §6, §7; plan 0032, T22) in a DI scope of its own, whose execution context is
// built from the row: origin job, actor Principal.System("job:<name>"), never the user the row names; tenant, correlation id and initiator
// from the row, and the initiator grants nothing. The handler runs through the reduced pipeline of an entry point, within the row's timeout
// when it has one, else the handler's. A job with a tenant is completed in the handler's unit of work, so its completion commits with the
// handler's changes, and a completion that finds the claim lost fails that unit of work, so they roll back. A job without a tenant is left
// for the runner to complete after the commit (Q2). Every failure, an exception included, is returned as an outcome for the runner to
// settle (T25); only a cancellation of the runner's token passes. Each attempt is the span yaf.job {JobName} and is timed (T26); it runs
// without the runner's execution context, so the runner's log scope and span are neither in the job's records nor its parent. A row of queue
// cron is an occurrence of a cron job (T29): origin cron, actor Principal.System("cron:<name>"), no tenant and no initiator, run by
// CronExecution.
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
        JobOutcome outcome;
        try
        {
            outcome = await RunInScopeAsync(job, activity, ct).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException && !(exception is OperationCanceledException && ct.IsCancellationRequested))
        {
            // Also an exception of the scope itself, such as a service that fails as the scope disposes it.
            activity?.SetStatus(ActivityStatusCode.Error);
            outcome = JobOutcome.Failed(exception);
        }

        _telemetry.Ran(job, Stopwatch.GetElapsedTime(started));
        return outcome;
    }

    // The execution context, and with it the log scope, ends after the DI scope, also when the DI scope throws as it disposes, so the records
    // its services write as they are disposed, such as a DbContext's and its connection's, carry the job's scope (12 §1, §2 rule 6). No job
    // code runs then: the handler has returned, and only the services being disposed can still read the context.
    private async ValueTask<JobOutcome> RunInScopeAsync(StoredJob job, Activity? activity, CancellationToken ct)
    {
        IDisposable? context = null;
        try
        {
            var scope = scopes.CreateAsyncScope();
            await using (scope.ConfigureAwait(false))
            {
                var provider = scope.ServiceProvider;
                JobsTelemetry.Correlate(activity, job, provider.GetRequiredService<YafActivity>());
                var seed = job.Queue == CronExecution.Queue
                    ? new ExecutionContextSeed(job.Tenant, CronExecution.Actor(job.Name), null, job.CorrelationId, CronExecution.Origin)
                    : new ExecutionContextSeed(job.Tenant, Principal.System($"job:{job.Name}"), job.Initiator, job.CorrelationId, Origin);
                context = provider.GetRequiredService<IExecutionContextScopeFactory>().Begin(seed);
                return await RunHandlerAsync(provider, job, activity, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            context?.Dispose();
        }
    }

    private async ValueTask<JobOutcome> RunHandlerAsync(IServiceProvider provider, StoredJob job, Activity? activity, CancellationToken ct)
    {
        var work = job.Queue == CronExecution.Queue ? CronExecution.Prepare(provider, job) : Prepare(provider, job);
        var lost = false;
        var (result, refused) = await provider.GetRequiredService<EntryPointPipeline>().RunGuardedAsync(
            work.Payload, work.HandlerType, job.Timeout,
            async token =>
            {
                var handled = await work.InvokeAsync(token).ConfigureAwait(false);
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
            : refused ? JobOutcome.Refused(result.Errors)
            : JobOutcome.Of(result.Errors);
    }

    private Work Prepare(IServiceProvider provider, StoredJob job)
    {
        var entry = registry.TryFind(job.Name, out var found)
            ? found
            : throw new InvalidOperationException(
                $"No job type of this host is named {job.Name}: register its handler in AddYafJobs, or deploy the rename after its queue has drained.");
        var payload = (IJob)serializer.Read(provider.GetRequiredService<JobPayloadProtection>().Restore(job), entry.Type);
        var context = new JobContext(job.Id, job.Name, job.Queue, job.Attempts + 1);
        return new Work(payload, entry.Handler.HandlerType, token => entry.Handler.InvokeAsync(provider, payload, context, token));
    }

    // What the pipeline runs for one row: the payload its input guard reads, the type whose [Timeout] sets the limit, and the handler's call.
    internal readonly record struct Work(object Payload, Type HandlerType, Func<CancellationToken, ValueTask<Result>> InvokeAsync);
}
