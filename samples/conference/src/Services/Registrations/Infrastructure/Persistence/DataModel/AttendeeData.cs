using YAF.Persistence.EfCore;
using YAF.Samples.Conference.Registrations.Domain.Attendees;

namespace YAF.Samples.Conference.Registrations.Infrastructure.Persistence.DataModel;

/// <summary>
/// The stored state of an attendee. The generator emits its members from <see cref="Attendee.IMemento"/>, with the storage shape of field
/// protection for the personal members that are not stored in clear (05 §1, §6).
/// </summary>
[MementoData]
internal sealed partial class AttendeeData : Attendee.IMemento;
