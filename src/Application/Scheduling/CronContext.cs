using YAF.Application.Jobs;
using YAF.Core.Ids;

namespace YAF.Application.Scheduling;

/// <summary>What the framework gives an <see cref="ICronJob"/> for one occurrence (<c>07</c> §3). The framework provides the implementation.</summary>
public abstract class CronContext
{
    /// <summary>Gets the cron job's name (<see cref="CronJobAttribute"/>).</summary>
    public abstract string Name { get; }

    /// <summary>Gets the occurrence being run: the time the schedule named, not the time the job started.</summary>
    public abstract DateTimeOffset ScheduledFor { get; }

    /// <summary>
    /// Runs <paramref name="schedule"/> once per tenant of <paramref name="tenants"/>, in that tenant's execution context and in a scope and
    /// unit of work of its own, still as the cron job's system principal, so that it can schedule an ordinary job in that tenant.
    /// </summary>
    /// <param name="tenants">The tenants to fan out to, usually listed under a cross-tenant elevation.</param>
    /// <param name="schedule">
    /// Receives the tenant, that tenant's <see cref="IJobScheduler"/> and a token. The cron job's own scheduler belongs to a scope without a
    /// tenant; use the one given here.
    /// </param>
    /// <param name="ct">Cancels the fan-out.</param>
    /// <returns>A task that completes when the delegate has run for every tenant.</returns>
    /// <exception cref="ArgumentException"><paramref name="tenants"/> holds the empty tenant id; no tenant has run.</exception>
    /// <exception cref="AggregateException">
    /// The delegate or the unit of work failed for one tenant or more. Each of them rolled back alone, and the other tenants ran and committed.
    /// Each tenant that failed is logged with its id, the exception's type and the unit of work's error codes.
    /// </exception>
    /// <remarks>
    /// <para>This is the only way application code reaches another tenant's context; the factory behind it is internal to the framework.</para>
    /// <para>
    /// A failure of the fan-out fails the cron job, which is then retried. The retry runs the delegate again for every tenant listed, those
    /// that committed included, so the delegate must be idempotent per tenant.
    /// </para>
    /// </remarks>
    public abstract ValueTask ForEachTenantAsync(
        IReadOnlyCollection<TenantId> tenants,
        Func<TenantId, IJobScheduler, CancellationToken, ValueTask> schedule,
        CancellationToken ct);
}
