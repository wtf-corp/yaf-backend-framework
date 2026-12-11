using YAF.Samples.Conference.Contracts.Catalog;

namespace YAF.Samples.Conference.Registrations.Application.Sessions;

/// <summary>
/// Keeps Registrations' summary of each session Catalog published (16 §1.1). The application owns this port; the service's infrastructure
/// implements it. Nothing is written before the unit of work commits.
/// </summary>
public interface ISessionSummaries
{
    /// <summary>
    /// Inserts the summary of a session the caller's tenant does not have yet, or replaces the title, start and capacity of the one it has,
    /// to be written when the unit of work commits.
    /// </summary>
    /// <param name="summary">The session's summary.</param>
    /// <param name="ct">Cancels the operation.</param>
    /// <returns>A task that completes when the summary is inserted or updated in the unit of work.</returns>
    ValueTask UpsertAsync(SessionSummary summary, CancellationToken ct);
}
