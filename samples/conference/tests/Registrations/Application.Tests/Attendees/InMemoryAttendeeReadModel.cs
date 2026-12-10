using YAF.Samples.Conference.Registrations.Application.Attendees;
using YAF.Samples.Conference.Registrations.Application.Attendees.GetAttendee;
using YAF.Samples.Conference.Registrations.Application.Attendees.ListAttendees;
using YAF.Samples.Conference.Registrations.Domain.Attendees;

namespace YAF.Samples.Conference.Registrations.Application.Tests.Attendees;

/// <summary>The attendee read model of the application tests: responses in memory, by id (15 §3.1).</summary>
internal sealed class InMemoryAttendeeReadModel : IAttendeeReadModel
{
    private readonly Dictionary<AttendeeId, GetAttendeeResponse> _attendees = [];

    public void Add(GetAttendeeResponse attendee) => _attendees.Add(attendee.Id, attendee);

    public ValueTask<GetAttendeeResponse?> GetAsync(AttendeeId id, CancellationToken ct) =>
        ValueTask.FromResult(_attendees.GetValueOrDefault(id));

    public ValueTask<IReadOnlyList<AttendeeResponse>> ListAsync(int offset, int limit, CancellationToken ct) =>
        ValueTask.FromResult<IReadOnlyList<AttendeeResponse>>(
        [
            .. _attendees.Values
                .OrderBy(attendee => attendee.FamilyName, StringComparer.Ordinal)
                .ThenBy(attendee => attendee.Id.Value)
                .Skip(offset)
                .Take(limit)
                .Select(attendee => new AttendeeResponse(attendee.Id, attendee.Email, attendee.GivenName, attendee.FamilyName)),
        ]);
}
