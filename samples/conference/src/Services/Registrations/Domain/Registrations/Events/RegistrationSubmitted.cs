using YAF.Domain.Events;
using YAF.Samples.Conference.Registrations.Domain.Attendees;

namespace YAF.Samples.Conference.Registrations.Domain.Registrations.Events;

/// <summary>A registration was submitted and waits for its seat.</summary>
/// <param name="RegistrationId">The id of the submitted registration.</param>
/// <param name="AttendeeId">The id of the attendee it is for.</param>
/// <param name="SessionId">The id of the session it is for.</param>
public sealed record RegistrationSubmitted(RegistrationId RegistrationId, AttendeeId AttendeeId, SessionId SessionId) : DomainEvent;
