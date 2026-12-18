using YAF.Core;
using YAF.Core.Classification;
using YAF.Domain.Mementos;

namespace YAF.Samples.Conference.Catalog.Domain.Sessions;

public sealed partial class Seat
{
    /// <summary>
    /// The stored state of a seat, implemented by the data class of the service's infrastructure. It holds ids only and no personal data.
    /// </summary>
    public interface IMemento : IOwnedEntityMemento
    {
        /// <summary>Gets or sets the id of the registration the seat is reserved for, as Registrations sends it.</summary>
        [PublicData]
        RegistrationId RegistrationId { get; set; }
    }

    /// <inheritdoc />
    protected override void SnapshotCore(IMemento memento)
    {
        Guard.NotNull(memento);
        memento.RegistrationId = RegistrationId;
    }

    /// <inheritdoc />
    protected override void RestoreCore(IMemento memento)
    {
        Guard.NotNull(memento);
        RegistrationId = memento.RegistrationId;
    }
}
