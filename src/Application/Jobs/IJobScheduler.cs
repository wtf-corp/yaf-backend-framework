namespace YAF.Application.Jobs;

/// <summary>
/// Schedules jobs (<c>07</c> §1). <see cref="Schedule{T}"/> adds a row to <c>yaf_jobs</c> in the current unit of work, so that a failed
/// command schedules nothing; the job runner runs it after the commit, with retries.
/// </summary>
/// <remarks>
/// The row captures the tenant, the correlation id, the trace context and the initiator of the work that scheduled it. The job runs in
/// that tenant as the service's system principal, with the initiator recorded for audit. <see cref="ScheduleDetachedAsync{T}"/> is for
/// code outside any unit of work: it writes the row in a transaction of its own.
/// </remarks>
/// <example>
/// <code language="csharp">
/// internal sealed class RemindOnSessionPublished(IJobScheduler jobs) : IDomainEventHandler&lt;SessionPublished&gt;
/// {
///     public ValueTask&lt;Result&gt; HandleAsync(SessionPublished domainEvent, CancellationToken ct)
///     {
///         jobs.Schedule(new SendSessionReminder(domainEvent.SessionId.Value), new JobOptions(DeduplicationKey: domainEvent.SessionId.ToString()));
///         return ValueTask.FromResult(Result.Success());
///     }
/// }
/// </code>
/// </example>
public interface IJobScheduler
{
    /// <summary>Adds <paramref name="job"/> to the current unit of work; it is stored only when that unit of work commits.</summary>
    /// <typeparam name="T">The job type; it carries <see cref="JobAttribute"/>.</typeparam>
    /// <param name="job">The job to schedule.</param>
    /// <param name="options">The earliest time, attempts, queue, deduplication key and timeout, if any.</param>
    /// <exception cref="InvalidOperationException">
    /// No unit of work is open. Or the job type is not registered: its handler's assembly is not given to <c>AddHandlersFrom</c> in
    /// <c>AddYafJobs</c>. Or the context has no tenant and no cross-tenant elevation is open. Nothing is added.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// The queue is <c>cron</c>, which is reserved for the cron trigger, or this host does not configure it under <c>Jobs:Queues</c>. Or the
    /// payload is refused: a string holds a control character or invalid Unicode, or the JSON is larger than 1 MiB. Nothing is added.
    /// </exception>
    void Schedule<T>(T job, JobOptions? options = null)
        where T : IJob;

    /// <summary>Stores <paramref name="job"/> in a transaction of its own, outside any unit of work.</summary>
    /// <typeparam name="T">The job type; it carries <see cref="JobAttribute"/>.</typeparam>
    /// <param name="job">The job to schedule.</param>
    /// <param name="options">The earliest time, attempts, queue, deduplication key and timeout, if any.</param>
    /// <param name="ct">Cancels the write.</param>
    /// <returns>A task that completes when the row is committed.</returns>
    /// <exception cref="InvalidOperationException">
    /// The job type is not registered. Or the job has no tenant: a detached job is refused without a tenant, also inside a cross-tenant
    /// elevation, because its own transaction opens no elevation. Use <see cref="Schedule{T}"/> in the elevation's unit of work instead.
    /// Nothing is written.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// The queue is <c>cron</c> or not configured under <c>Jobs:Queues</c>, or the payload is refused, as for <see cref="Schedule{T}"/>.
    /// Nothing is written.
    /// </exception>
    ValueTask ScheduleDetachedAsync<T>(T job, JobOptions? options, CancellationToken ct)
        where T : IJob;
}
