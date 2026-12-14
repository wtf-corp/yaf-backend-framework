using YAF.Samples.Conference.Contracts.Catalog;

namespace YAF.Samples.Conference.Registrations.Application.Sessions;

/// <summary>
/// Reads session summaries for the queries. The application owns this port; the service's infrastructure implements it with reads that
/// track nothing (05 §3). Query handlers use it instead of <see cref="ISessionSummaries"/>.
/// </summary>
public interface ISessionSummaryReadModel
{
    /// <summary>Reads the summary of one session.</summary>
    /// <param name="id">The session's id, as Catalog's contracts carry it.</param>
    /// <param name="ct">Cancels the operation.</param>
    /// <returns>The summary, or <see langword="null"/> when no summary of the session is visible to the caller.</returns>
    ValueTask<SessionSummary?> GetAsync(SessionId id, CancellationToken ct);
}
