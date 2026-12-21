using YAF.Samples.Conference.Registrations.Domain.Registrations;

namespace YAF.Samples.Conference.Registrations.Application.Registrations;

/// <summary>
/// Stores registrations. The application owns this port; the service's infrastructure implements it. Nothing is written before the unit of
/// work commits.
/// </summary>
public interface IRegistrationRepository
{
    /// <summary>Adds a new registration, to be inserted when the unit of work commits.</summary>
    /// <param name="aggregate">The new registration.</param>
    /// <param name="ct">Cancels the operation.</param>
    /// <returns>A task that completes when the registration is added.</returns>
    ValueTask AddAsync(Registration aggregate, CancellationToken ct);

    /// <summary>Finds a registration by its id.</summary>
    /// <param name="id">The registration's id.</param>
    /// <param name="ct">Cancels the operation.</param>
    /// <returns>The registration, or <see langword="null"/> when none with the id is visible to the caller.</returns>
    ValueTask<Registration?> FindAsync(RegistrationId id, CancellationToken ct);

    /// <summary>Marks a changed registration, to be updated when the unit of work commits.</summary>
    /// <param name="aggregate">The changed registration.</param>
    /// <param name="ct">Cancels the operation.</param>
    /// <returns>A task that completes when the registration is marked.</returns>
    ValueTask UpdateAsync(Registration aggregate, CancellationToken ct);

    /// <summary>
    /// Lists one page of the ids of the open registrations of a session, those still <see cref="RegistrationStatus.Pending"/> or
    /// <see cref="RegistrationStatus.Confirmed"/>, for the fan-out that cancels them when the session is cancelled. A page holds the ids
    /// after <paramref name="after"/>, in order, so the next page starts after the last id of this one.
    /// </summary>
    /// <param name="sessionId">The session's id.</param>
    /// <param name="after">The last id of the page before, or <see langword="null"/> for the first page.</param>
    /// <param name="limit">The most ids the page holds.</param>
    /// <param name="ct">Cancels the operation.</param>
    /// <returns>The ids, ordered; fewer than <paramref name="limit"/> on the last page, and empty when there are no more open registrations
    /// visible to the caller.</returns>
    ValueTask<IReadOnlyList<RegistrationId>> ListOpenOfSessionAsync(SessionId sessionId, RegistrationId? after, int limit, CancellationToken ct);
}
