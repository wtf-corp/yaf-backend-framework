using YAF.Core.Ids;

namespace YAF.Samples.Conference.Registrations.Domain.Attendees;

/// <summary>The id of an <see cref="Attendee"/>, assigned by the domain when the attendee is registered.</summary>
[TypedId]
public readonly partial record struct AttendeeId;
