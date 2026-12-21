using YAF.Application;
using YAF.Application.Jobs;
using YAF.Core.Results;
using YAF.Samples.Conference.Registrations.Domain.Registrations;

namespace YAF.Samples.Conference.Registrations.Application.Registrations.CancelForSession;

/// <summary>
/// Schedules one <see cref="CancelRegistrationOfCancelledSession"/> per open registration of the session. Each job carries the registration as
/// its deduplication key, so a fan-out that runs twice adds no second job for a registration whose job is still open, and a registration
/// already cancelled is no longer listed (07 §1.1). It reads the open registrations in pages, each after the last id of the one before, until a
/// page is not full; all its jobs commit with its own completion.
/// </summary>
#region fan-out
internal sealed class CancelRegistrationsForSessionHandler(IDispatcher dispatcher, IJobScheduler scheduler)
    : IJobHandler<CancelRegistrationsForSession>
{
    /// <summary>The most registrations one page holds.</summary>
    internal const int PageSize = 100;

    public async ValueTask<Result> HandleAsync(CancelRegistrationsForSession job, JobContext context, CancellationToken ct)
    {
        var session = SessionId.From(job.SessionId);
        RegistrationId? after = null;
        IReadOnlyList<RegistrationId> page;
        do
        {
            var open = await dispatcher.SendAsync(new ListOpenRegistrationsOfSessionQuery(session, after, PageSize), ct).ConfigureAwait(false);
            if (open.IsFailure)
            {
                return Result.Failure(open.Errors);
            }

            page = open.Value;
            foreach (var registration in page)
            {
                scheduler.Schedule(
                    new CancelRegistrationOfCancelledSession(registration.Value),
                    new JobOptions(DeduplicationKey: $"registrations.cancel-registration-of-cancelled-session:{registration}"));
                after = registration;
            }
        }
        while (page.Count == PageSize);

        return Result.Success();
    }
}
#endregion
