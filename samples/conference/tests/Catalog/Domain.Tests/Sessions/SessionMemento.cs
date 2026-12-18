using YAF.Domain.ValueObjects;
using YAF.Samples.Conference.Catalog.Domain.Sessions;

namespace YAF.Samples.Conference.Catalog.Domain.Tests.Sessions;

// Stands in for the data class that the service's infrastructure declares for the memento; the domain tests reference no EF Core.
internal sealed class SessionMemento : Session.IMemento
{
    public Guid Id { get; set; }

    public Guid Version { get; set; }

    public Guid TenantId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public Guid CreatedBy { get; set; }

    public DateTimeOffset ModifiedAt { get; set; }

    public Guid ModifiedBy { get; set; }

    public string Title { get; set; } = string.Empty;

    public int Capacity { get; set; }

    public SessionStatus Status { get; set; }

    // Filled by Snapshot, or by the store before Restore reads it.
    public SessionFormat Format { get; set; } = null!;

    public Money Price { get; set; } = null!;

    public Period? Schedule { get; set; }

    public IList<Speaker.IMemento> Speakers { get; } = [];

    public Speaker.IMemento NewSpeaker() => new SpeakerMemento();

    public IList<Seat.IMemento> Seats { get; } = [];

    public Seat.IMemento NewSeat() => new SeatMemento();
}
