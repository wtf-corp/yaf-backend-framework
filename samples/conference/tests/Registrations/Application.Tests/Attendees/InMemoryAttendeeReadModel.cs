using YAF.Samples.Conference.Registrations.Application.Attendees;
using YAF.Samples.Conference.Registrations.Application.Attendees.GetAttendee;
using YAF.Samples.Conference.Registrations.Application.Attendees.ListAttendees;
using YAF.Samples.Conference.Registrations.Domain.Attendees;

namespace YAF.Samples.Conference.Registrations.Application.Tests.Attendees;

/// <summary>
/// The attendee read model of the application tests: responses in memory, by id (15 §3.1). It refuses a page the port does not allow, a
/// negative offset or a limit below one, so that a handler that passes one fails its test. It counts the reads that return an attendee's
/// data, so that a test can show a handler reads none.
/// </summary>
internal sealed class InMemoryAttendeeReadModel : IAttendeeReadModel
{
    private readonly Dictionary<AttendeeId, GetAttendeeResponse> _attendees = [];

    /// <summary>Gets how many reads returned, or would have returned, an attendee's data.</summary>
    public int DataReads { get; private set; }

    public void Add(GetAttendeeResponse attendee) => _attendees.Add(attendee.Id, attendee);

    public ValueTask<bool> ExistsAsync(AttendeeId id, CancellationToken ct) => ValueTask.FromResult(_attendees.ContainsKey(id));

    public ValueTask<GetAttendeeResponse?> GetAsync(AttendeeId id, CancellationToken ct)
    {
        DataReads++;
        return ValueTask.FromResult(_attendees.GetValueOrDefault(id));
    }

    public ValueTask<IReadOnlyList<AttendeeResponse>> ListAsync(int offset, int limit, CancellationToken ct)
    {
        DataReads++;
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        return ValueTask.FromResult<IReadOnlyList<AttendeeResponse>>(
        [
            .. _attendees.Values
                .OrderBy(attendee => attendee.FamilyName, StringComparer.Ordinal)
                .ThenBy(attendee => attendee.Id.Value)
                .Skip(offset)
                .Take(limit)
                .Select(attendee => new AttendeeResponse(attendee.Id, attendee.Email, attendee.GivenName, attendee.FamilyName)),
        ]);
    }
}
