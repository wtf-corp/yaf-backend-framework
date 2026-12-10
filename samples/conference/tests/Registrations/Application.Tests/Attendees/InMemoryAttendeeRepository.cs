using YAF.Application.UnitOfWork;
using YAF.Samples.Conference.Registrations.Application.Attendees;
using YAF.Samples.Conference.Registrations.Domain.Attendees;
using YAF.Testing;

namespace YAF.Samples.Conference.Registrations.Application.Tests.Attendees;

/// <summary>The attendee repository of the application tests: attendees in memory, by id (15 §3.1).</summary>
internal sealed class InMemoryAttendeeRepository(IAggregateTracker tracker)
    : InMemoryRepository<Attendee, AttendeeId>(tracker, attendee => attendee.Id), IAttendeeRepository;
