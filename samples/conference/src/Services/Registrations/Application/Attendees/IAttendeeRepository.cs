using YAF.Samples.Conference.Registrations.Domain.Attendees;

namespace YAF.Samples.Conference.Registrations.Application.Attendees;

/// <summary>
/// Stores attendees. The application owns this port; the service's infrastructure implements it. Nothing is written before the unit of
/// work commits.
/// </summary>
public interface IAttendeeRepository
{
    /// <summary>Adds a new attendee, to be inserted when the unit of work commits.</summary>
    /// <param name="aggregate">The new attendee.</param>
    /// <param name="ct">Cancels the operation.</param>
    /// <returns>A task that completes when the attendee is added.</returns>
    ValueTask AddAsync(Attendee aggregate, CancellationToken ct);
}
