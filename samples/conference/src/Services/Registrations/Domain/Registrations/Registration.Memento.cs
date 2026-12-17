using YAF.Core;
using YAF.Core.Classification;
using YAF.Domain.Mementos;
using YAF.Samples.Conference.Registrations.Domain.Attendees;

namespace YAF.Samples.Conference.Registrations.Domain.Registrations;

public sealed partial class Registration
{
    /// <summary>
    /// The stored state of a registration, implemented by the data class of the service's infrastructure. It holds ids, a status and a code,
    /// and no personal data of its own: the attendee's personal data stay in the attendee's memento.
    /// </summary>
    public interface IMemento : IAggregateMemento
    {
        /// <summary>Gets or sets the id of the attendee the registration is for: an id of this service, never published.</summary>
        [InternalData]
        AttendeeId AttendeeId { get; set; }

        /// <summary>Gets or sets the id of the session the registration is for, as Catalog publishes it.</summary>
        [PublicData]
        SessionId SessionId { get; set; }

        /// <summary>Gets or sets the lifecycle status; stored as its name.</summary>
        [PublicData]
        RegistrationStatus Status { get; set; }

        /// <summary>Gets or sets the code of why the registration was rejected or cancelled, or <see langword="null"/> while it is neither.</summary>
        [PublicData]
        string? Reason { get; set; }
    }

    /// <inheritdoc />
    protected override void SnapshotCore(IMemento memento)
    {
        Guard.NotNull(memento);
        memento.AttendeeId = AttendeeId;
        memento.SessionId = SessionId;
        memento.Status = Status;
        memento.Reason = Reason;
    }

    /// <inheritdoc />
    protected override void RestoreCore(IMemento memento)
    {
        Guard.NotNull(memento);
        AttendeeId = memento.AttendeeId;
        SessionId = memento.SessionId;
        Status = memento.Status;
        Reason = memento.Reason;
    }
}
