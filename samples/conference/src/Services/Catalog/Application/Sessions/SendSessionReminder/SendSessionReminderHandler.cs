using YAF.Application.Jobs;
using YAF.Core.Results;
using YAF.Samples.Conference.Catalog.Domain.Sessions;

namespace YAF.Samples.Conference.Catalog.Application.Sessions.SendSessionReminder;

/// <summary>
/// Reminds of a session that is still published, through <see cref="ISessionReminders"/> with the job's id as idempotency key, so that a
/// job that runs twice reminds once (07 §1.1). A session cancelled or gone since the job was scheduled gets no reminder, and the job
/// succeeds: there is nothing left to do.
/// </summary>
#region job-handler
internal sealed class SendSessionReminderHandler(ISessionRepository sessions, ISessionReminders reminders) : IJobHandler<SendSessionReminder>
{
    public async ValueTask<Result> HandleAsync(SendSessionReminder job, JobContext context, CancellationToken ct)
    {
        var session = await sessions.FindAsync(SessionId.From(job.SessionId), ct).ConfigureAwait(false);
        if (session is not { Status: SessionStatus.Published })
        {
            return Result.Success();
        }

        return await reminders.RemindAsync(session.Id, context.JobId.ToString(), ct).ConfigureAwait(false);
    }
}
#endregion
