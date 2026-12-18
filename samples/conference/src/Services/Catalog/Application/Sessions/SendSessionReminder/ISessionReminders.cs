using YAF.Core.Results;
using YAF.Samples.Conference.Catalog.Domain.Sessions;

namespace YAF.Samples.Conference.Catalog.Application.Sessions.SendSessionReminder;

/// <summary>
/// Reminds the people of a session that it starts soon. The application owns this port; the service's infrastructure implements it with
/// the channel it reminds through.
/// </summary>
#region port
public interface ISessionReminders
{
    /// <summary>Sends the reminder of a session. A second call with the same key sends nothing more.</summary>
    /// <param name="sessionId">The session's id.</param>
    /// <param name="idempotencyKey">The key that makes a repeated call a no-op: the id of the job that reminds (07 §1.1).</param>
    /// <param name="ct">Cancels the operation.</param>
    /// <returns>Success, or the errors of the channel; a failure makes the job try again.</returns>
    ValueTask<Result> RemindAsync(SessionId sessionId, string idempotencyKey, CancellationToken ct);
}
#endregion
