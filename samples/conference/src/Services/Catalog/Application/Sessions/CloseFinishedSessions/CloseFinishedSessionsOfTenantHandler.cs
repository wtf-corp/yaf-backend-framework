using YAF.Application.Jobs;
using YAF.Core.Results;

namespace YAF.Samples.Conference.Catalog.Application.Sessions.CloseFinishedSessions;

/// <summary>
/// Closes the tenant's sessions that have ended, at most <see cref="Limit"/> in one run, so that a run stays short; the cron job's next
/// occurrence closes the rest. A job that runs twice finds the sessions closed already and succeeds (07 §1.1).
/// </summary>
#region tenant-job
internal sealed class CloseFinishedSessionsOfTenantHandler(ISessionRepository sessions, TimeProvider time)
    : IJobHandler<CloseFinishedSessionsOfTenant>
{
    internal const int Limit = 100;

    public async ValueTask<Result> HandleAsync(CloseFinishedSessionsOfTenant job, JobContext context, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        foreach (var session in await sessions.ListFinishedAsync(now, Limit, ct).ConfigureAwait(false))
        {
            var closed = session.Close(now);
            if (closed.IsFailure)
            {
                return closed;
            }

            await sessions.UpdateAsync(session, ct).ConfigureAwait(false);
        }

        return Result.Success();
    }
}
#endregion
