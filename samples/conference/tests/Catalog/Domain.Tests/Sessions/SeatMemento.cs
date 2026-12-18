using YAF.Samples.Conference.Catalog.Domain.Sessions;

namespace YAF.Samples.Conference.Catalog.Domain.Tests.Sessions;

// Stands in for the data class that the service's infrastructure declares for the memento; the domain tests reference no EF Core.
internal sealed class SeatMemento : Seat.IMemento
{
    public Guid Id { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public Guid CreatedBy { get; set; }

    public DateTimeOffset ModifiedAt { get; set; }

    public Guid ModifiedBy { get; set; }

    public RegistrationId RegistrationId { get; set; }
}
