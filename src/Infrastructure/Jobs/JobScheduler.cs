using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using YAF.Application.Context;
using YAF.Application.Jobs;
using YAF.Application.UnitOfWork;
using YAF.Core.Ids;
using YAF.Core.Results;

namespace YAF.Infrastructure.Jobs;

// Schedules a job by adding its row through the store in the scope's unit of work (07 §1; plan 0032, T20): the row carries the tenant, the
// correlation id, the trace context and the initiator of the context, and the payload as JobPayloadSerializer writes it, encrypted by
// JobPayloadProtection when the job type is classified (T21). A job without a tenant is scheduled only inside an elevation (Q2), and the queue
// cron is the trigger's alone. One per scope, so that the ids it gives sort in schedule order: Guid.CreateVersion7 orders by the millisecond
// only, so each id takes a millisecond after the one before, as OutboxPublisher's.
internal sealed class JobScheduler(
    IJobStore store, IExecutionContextAccessor accessor, ITenantScope tenants, JobRegistry registry, JobPayloadSerializer serializer,
    JobPayloadProtection protection, IOptions<JobsOptions> options, IServiceScopeFactory scopes, TimeProvider time)
    : IJobScheduler
{
    private const string CronQueue = "cron";

    private DateTimeOffset _lastIdTime = DateTimeOffset.MinValue;

    // A second job with the key of an open one is a no-op: the store writes nothing.
    public void Schedule<T>(T job, JobOptions? options = null)
        where T : IJob => store.TryAdd(Row(job, options));

    // The row is made in the caller's context and written in a scope and unit of work of their own, which begin with that context; the work
    // raises no domain event, so the unit of work fails only by throwing. That scope has no elevation, so a row without a tenant is refused (Q2).
    public async ValueTask ScheduleDetachedAsync<T>(T job, JobOptions? options, CancellationToken ct)
        where T : IJob
    {
        var row = Row(job, options);
        if (row.Tenant is null)
        {
            throw new InvalidOperationException($"Job {row.Name} has no tenant and cannot be scheduled detached: use Schedule inside the elevation's unit of work.");
        }

        var context = accessor.Current;
        var scope = scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            using (scope.ServiceProvider.GetRequiredService<IExecutionContextScopeFactory>().Begin(
                new ExecutionContextSeed(context.TenantId, context.Actor, context.Initiator, context.CorrelationId, context.Origin) { AdditionalTenants = context.AdditionalTenants }))
            {
                await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().ExecuteAsync(
                    _ =>
                    {
                        scope.ServiceProvider.GetRequiredService<IJobStore>().TryAdd(row);
                        return ValueTask.FromResult(Result.Success());
                    },
                    ct).ConfigureAwait(false);
            }
        }
    }

    private StoredJob Row(IJob job, JobOptions? jobOptions)
    {
        ArgumentNullException.ThrowIfNull(job);
        var type = job.GetType();
        var entry = registry.TryFind(type, out var found)
            ? found
            : throw new InvalidOperationException(
                $"Job type {type} is not registered: call AddHandlersFrom with the assembly of its handler in AddYafJobs.");
        var queue = jobOptions?.Queue ?? "default";
        if (queue == CronQueue)
        {
            throw new ArgumentException(
                $"Job {entry.Name} cannot be scheduled to the queue cron: it is reserved for the cron trigger. Choose another queue.", nameof(jobOptions));
        }

        if (!options.Value.Queues.ContainsKey(queue))
        {
            throw new ArgumentException(
                $"Job {entry.Name} names the queue {queue}, which this host does not run: configure Jobs:Queues:{queue}.", nameof(jobOptions));
        }

        var context = accessor.Current;
        if (context.TenantId is null && !tenants.IsCrossTenant)
        {
            throw new InvalidOperationException(
                $"Job {entry.Name} has no tenant to run in: schedule a job without a tenant only inside a cross-tenant elevation (ITenantElevation).");
        }

        var now = time.GetUtcNow();
        var id = NextId(now);
        var payload = protection.Stored(entry, id, context.TenantId, serializer.Write(job, entry.Name));
        var activity = Activity.Current;
        return new StoredJob(id, context.TenantId, entry.Name, queue, payload, context.CorrelationId,
            jobOptions?.MaxAttempts ?? options.Value.MaxAttempts, now)
        {
            // An operation a user started directly has the user as its actor and no initiator yet (04 §7, the table).
            Initiator = context.Initiator
                ?? (context.Actor is { Kind: PrincipalKind.User, UserId: { } user } ? new PrincipalRef(PrincipalKind.User, user) : null),
            TraceParent = context.TraceParent ?? (activity is { IdFormat: ActivityIdFormat.W3C } ? activity.Id : null),
            DeduplicationKey = jobOptions?.DeduplicationKey,
            Timeout = jobOptions?.Timeout,
            NotBefore = jobOptions?.NotBefore ?? now,
        };
    }

    private JobId NextId(DateTimeOffset now)
    {
        now = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMillisecond));
        _lastIdTime = now > _lastIdTime ? now : _lastIdTime.AddMilliseconds(1);
        return JobId.From(Guid.CreateVersion7(_lastIdTime));
    }
}
