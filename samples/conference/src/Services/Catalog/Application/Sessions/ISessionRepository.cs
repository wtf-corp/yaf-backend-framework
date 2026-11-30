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
}
