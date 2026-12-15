using YAF.Core.Results;

namespace YAF.Application.Jobs;

/// <summary>
/// Runs a job (<c>07</c> §1). The job runner calls the handler in its own scope, execution context and unit of work, so that the handler's
/// changes, its domain events, its outbox rows and the job's completion commit together.
/// </summary>
/// <typeparam name="TJob">The job type handled.</typeparam>
/// <remarks>
/// <para>
/// <b>A handler is idempotent.</b> A job may run more than once, for example when its claim expires while the handler still runs. Use
/// <see cref="JobContext.JobId"/> as the idempotency key of an external call; <see cref="JobContext.Attempt"/> says which attempt this is.
/// </para>
/// <para>
/// <b>Who a handler runs as.</b> A job runs in the tenant it was scheduled in, as the service's system principal. The user who scheduled it
/// is the initiator (<see cref="Context.IExecutionContext.Initiator"/>), for audit, stamps and correlation; it grants nothing, and the job
/// never runs as that user. A handler is an entry point: it may dispatch a request through <see cref="IDispatcher"/>, and then only a
/// <see cref="Authorization.SystemOnlyAttribute">[SystemOnly]</see> one. A handler that needs the initiating user's present rights asks
/// <see cref="Authorization.IPrivilegeSource"/> for that user explicitly.
/// </para>
/// <para>
/// A failed result or an exception rolls the handler's work back and the job is tried again with a backoff, until it has used its attempts
/// and is parked.
/// </para>
/// </remarks>
/// <example>
/// <code language="csharp">
/// internal sealed class SendSessionReminderHandler(ISessionReadModel sessions, IMailGateway mail) : IJobHandler&lt;SendSessionReminder&gt;
/// {
///     public async ValueTask&lt;Result&gt; HandleAsync(SendSessionReminder job, JobContext context, CancellationToken ct) { … }
/// }
/// </code>
/// </example>
public interface IJobHandler<in TJob>
    where TJob : IJob
{
    /// <summary>Runs <paramref name="job"/>.</summary>
    /// <param name="job">The job, read from its row's payload.</param>
    /// <param name="context">The job's id, name, queue and attempt.</param>
    /// <param name="ct">Cancels the work.</param>
    /// <returns>Success, which completes the job in the handler's unit of work; or the errors that roll the work back.</returns>
    ValueTask<Result> HandleAsync(TJob job, JobContext context, CancellationToken ct);
}
