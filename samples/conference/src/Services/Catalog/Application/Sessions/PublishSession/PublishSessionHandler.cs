using YAF.Application;
using YAF.Application.BusinessEvents;
using YAF.Application.Jobs;
using YAF.Application.Scheduling;
using YAF.Core.Results;
using YAF.Samples.Conference.Catalog.Domain.Sessions;

namespace YAF.Samples.Conference.Catalog.Application.Sessions.PublishSession;

/// <summary>
/// Loads the session, publishes it, records the business event <c>session.published</c> with the session's id and no other data, schedules
/// the reminder of a scheduled session for a day before it starts, or now when that has passed, moved out of the quiet hours, and stores the
/// session again; the unit of work saves all three, so a refused or rolled-back publication records and schedules nothing. A reminder that
/// would not be due before the session starts is not scheduled. The session's id is the reminder's deduplication key: a session has one
/// pending reminder.
/// </summary>
#region command-handler
internal sealed class PublishSessionHandler(ISessionRepository sessions, IBusinessEventRecorder events, IJobScheduler jobs, QuietHours quietHours, TimeProvider time)
    : IRequestHandler<PublishSessionCommand, Result>
{
    public async ValueTask<Result> HandleAsync(PublishSessionCommand request, CancellationToken ct)
    {
        var session = await sessions.FindAsync(request.Id, ct).ConfigureAwait(false);
        if (session is null)
        {
            return Session.Errors.NotFound;
        }

        var published = session.Publish();
        if (published.IsFailure)
        {
            return published;
        }

        events.Record(new BusinessEvent("session.published", session.Id));

        #region schedule
        if (session.Schedule is { } schedule)
        {
            var dayBefore = schedule.Start.AddDays(-1);
            var now = time.GetUtcNow();
            var remindAt = quietHours.NotBefore(dayBefore > now ? dayBefore : now);
            if (remindAt < schedule.Start)
            {
                jobs.Schedule(
                    new SendSessionReminder.SendSessionReminder(session.Id.Value),
                    new JobOptions(NotBefore: remindAt, DeduplicationKey: session.Id.ToString()));
            }
        }
        #endregion

        await sessions.UpdateAsync(session, ct).ConfigureAwait(false);
        return Result.Success();
    }
}
#endregion
