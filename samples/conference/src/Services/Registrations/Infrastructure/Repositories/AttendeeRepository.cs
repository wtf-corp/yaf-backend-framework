using YAF.Application.UnitOfWork;
using YAF.Persistence.EfCore;
using YAF.Samples.Conference.Registrations.Application.Attendees;
using YAF.Samples.Conference.Registrations.Domain.Attendees;
using YAF.Samples.Conference.Registrations.Infrastructure.Persistence;
using YAF.Samples.Conference.Registrations.Infrastructure.Persistence.DataModel;

namespace YAF.Samples.Conference.Registrations.Infrastructure.Repositories;

/// <summary>Stores attendees through their data class; the unit of work saves (05 §3).</summary>
internal sealed class AttendeeRepository(RegistrationsDbContext db, IAggregateTracker tracker)
    : AggregateRepository<Attendee, AttendeeId, AttendeeData, Attendee.IMemento>(db, tracker), IAttendeeRepository
{
    // An attendee has no children.
    protected override IQueryable<AttendeeData> WithChildren(IQueryable<AttendeeData> source) => source;
}
