using YAF.Samples.Conference.Catalog.Application.Sessions.GetSession;
using YAF.Samples.Conference.Catalog.Domain.Sessions;

namespace YAF.Samples.Conference.Catalog.Application.Sessions;

/// <summary>
/// Reads sessions for the queries. The application owns this port; the service's infrastructure implements it with projections that
/// track nothing (05 §3). Query handlers use it instead of <see cref="ISessionRepository"/>.
/// </summary>
public interface ISessionReadModel
{
    /// <summary>Reads one session.</summary>
    /// <param name="id">The session's id.</param>
    /// <param name="ct">Cancels the operation.</param>
    /// <returns>The session, or <see langword="null"/> when no session with the id is visible to the caller.</returns>
    ValueTask<GetSessionResponse?> GetAsync(SessionId id, CancellationToken ct);

    /// <summary>Counts the sessions visible to the caller: those of its tenants, or of every tenant inside a cross-tenant elevation.</summary>
    /// <param name="ct">Cancels the operation.</param>
    /// <returns>The number of sessions.</returns>
    ValueTask<int> CountAsync(CancellationToken ct);

    /// <summary>Reads a page of the published sessions visible to the caller, ordered by title and then by id.</summary>
    /// <param name="offset">How many sessions to skip; not negative.</param>
    /// <param name="limit">How many sessions to return at most; at least one.</param>
    /// <param name="ct">Cancels the operation.</param>
    /// <returns>The sessions of the page, in order.</returns>
    ValueTask<IReadOnlyList<GetSessionResponse>> ListPublishedAsync(int offset, int limit, CancellationToken ct);
}
