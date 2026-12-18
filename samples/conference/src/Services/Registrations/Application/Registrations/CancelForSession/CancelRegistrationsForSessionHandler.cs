using YAF.Application;
using YAF.Application.Jobs;
using YAF.Core.Results;
using YAF.Samples.Conference.Registrations.Domain.Registrations;

namespace YAF.Samples.Conference.Registrations.Application.Registrations.CancelForSession;

/// <summary>
/// Schedules one <see cref="CancelRegistrationOfCancelledSession"/> per open registration of the session. Each job carries the registration as
/// its deduplication key, so a fan-out that runs twice adds no second job for a registration whose job is still open, and a registration
/// already cancelled is no longer listed (07 §1.1).
/// </summary>
#region fan-out
internal sealed class CancelRegistrationsForSessionHandler(IDispatcher dispatcher, IJobScheduler scheduler)
    : IJobHandler<CancelRegistrationsForSession>
{
    public async ValueTask<Result> HandleAsync(CancelRegistrationsForSession job, JobContext context, CancellationToken ct)
    {
        var open = await dispatcher.SendAsync(new ListOpenRegistrationsOfSessionQuery(SessionId.From(job.SessionId)), ct).ConfigureAwait(false);
        if (open.IsFailure)
        {
            return Result.Failure(open.Errors);
        }

        foreach (var registration in open.Value)
        {
            scheduler.Schedule(
                new CancelRegistrationOfCancelledSession(registration.Value),
                new JobOptions(DeduplicationKey: $"registrations.cancel-registration-of-cancelled-session:{registration}"));
        }

        return Result.Success();
    }
}
#endregion
