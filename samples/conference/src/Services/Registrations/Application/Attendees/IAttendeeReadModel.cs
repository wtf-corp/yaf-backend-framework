using YAF.Samples.Conference.Registrations.Application.Attendees.GetAttendee;
using YAF.Samples.Conference.Registrations.Application.Attendees.ListAttendees;
using YAF.Samples.Conference.Registrations.Domain.Attendees;

namespace YAF.Samples.Conference.Registrations.Application.Attendees;

/// <summary>
/// Reads attendees for the queries. The application owns this port; the service's infrastructure implements it with projections that
/// track nothing and unprotect the protected columns through the query helpers (05 §3, §6). Query handlers use it instead of
/// <see cref="IAttendeeRepository"/>.
/// </summary>
public interface IAttendeeReadModel
{
    /// <summary>Tells whether an attendee with the id is visible to the caller, without reading, and so without decrypting, its data.</summary>
    /// <param name="id">The attendee's id.</param>
    /// <param name="ct">Cancels the operation.</param>
    /// <returns><see langword="true"/> when the attendee is visible to the caller; an attendee of another tenant is not.</returns>
    ValueTask<bool> ExistsAsync(AttendeeId id, CancellationToken ct);

    /// <summary>Reads one attendee, with its protected members in clear.</summary>
    /// <param name="id">The attendee's id.</param>
    /// <param name="ct">Cancels the operation.</param>
    /// <returns>The attendee, or <see langword="null"/> when no attendee with the id is visible to the caller.</returns>
    ValueTask<GetAttendeeResponse?> GetAsync(AttendeeId id, CancellationToken ct);

    /// <summary>
    /// Reads a page of the attendees visible to the caller, ordered by family name and then by id, with their protected members in clear.
    /// </summary>
    /// <param name="offset">How many attendees to skip; not negative.</param>
    /// <param name="limit">How many attendees to return at most; at least one.</param>
    /// <param name="ct">Cancels the operation.</param>
    /// <returns>The attendees of the page, in order.</returns>
    ValueTask<IReadOnlyList<AttendeeResponse>> ListAsync(int offset, int limit, CancellationToken ct);
}
