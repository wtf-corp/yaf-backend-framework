using YAF.Samples.Conference.Catalog.Domain.Sessions;

namespace YAF.Samples.Conference.Catalog.Application.Sessions;

/// <summary>
/// Stores sessions. The application owns this port; the service's infrastructure implements it. Nothing is written before the unit of
/// work commits.
/// </summary>
public interface ISessionRepository
{
    /// <summary>Adds a new session, to be inserted when the unit of work commits.</summary>
    /// <param name="aggregate">The new session.</param>
    /// <param name="ct">Cancels the operation.</param>
    /// <returns>A task that completes when the session is added.</returns>
    ValueTask AddAsync(Session aggregate, CancellationToken ct);

    /// <summary>Finds a session by its id.</summary>
    /// <param name="id">The session's id.</param>
    /// <param name="ct">Cancels the operation.</param>
    /// <returns>The session, or <see langword="null"/> when none with the id is visible to the caller.</returns>
    ValueTask<Session?> FindAsync(SessionId id, CancellationToken ct);

    /// <summary>Finds the sessions <see cref="Session.Close"/> accepts at <paramref name="now"/>, ordered by id, for change.</summary>
    /// <param name="now">The current time.</param>
    /// <param name="limit">How many sessions to return at most; at least one.</param>
    /// <param name="ct">Cancels the operation.</param>
    /// <returns>At most <paramref name="limit"/> finished sessions visible to the caller.</returns>
    ValueTask<IReadOnlyList<Session>> ListFinishedAsync(DateTimeOffset now, int limit, CancellationToken ct);

    /// <summary>Marks a changed session, to be updated when the unit of work commits.</summary>
    /// <param name="aggregate">The changed session.</param>
    /// <param name="ct">Cancels the operation.</param>
    /// <returns>A task that completes when the session is marked.</returns>
    ValueTask UpdateAsync(Session aggregate, CancellationToken ct);
}
