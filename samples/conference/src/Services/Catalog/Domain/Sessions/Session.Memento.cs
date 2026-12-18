using YAF.Core;
using YAF.Core.Classification;
using YAF.Domain.Mementos;
using YAF.Domain.ValueObjects;

namespace YAF.Samples.Conference.Catalog.Domain.Sessions;

public sealed partial class Session
{
    /// <summary>
    /// The stored state of a session, implemented by the data class of the service's infrastructure. It holds no personal data of its own,
    /// so it names no data subject; each speaker is the data subject of its own memento.
    /// </summary>
    public interface IMemento : IAggregateMemento
    {
        /// <summary>Gets or sets the title, shown in the published programme.</summary>
        [PublicData]
        string Title { get; set; }

        /// <summary>Gets or sets how many attendees fit.</summary>
        int Capacity { get; set; }

        /// <summary>Gets or sets the lifecycle status; stored as its name.</summary>
        SessionStatus Status { get; set; }

        /// <summary>Gets or sets the format; stored by its code.</summary>
        SessionFormat Format { get; set; }

        /// <summary>Gets or sets the ticket price.</summary>
        Money Price { get; set; }

        /// <summary>Gets or sets when the session takes place, or <see langword="null"/> while it is not scheduled.</summary>
        Period? Schedule { get; set; }

        /// <summary>Gets the speakers' stored states, in the order the speakers were added.</summary>
        IList<Speaker.IMemento> Speakers { get; }

        /// <summary>Creates an empty stored state for a speaker the session does not have yet.</summary>
        /// <returns>The new speaker's stored state.</returns>
        Speaker.IMemento NewSpeaker();

        /// <summary>Gets the reserved seats' stored states, in the order the seats were reserved.</summary>
        IList<Seat.IMemento> Seats { get; }

        /// <summary>Creates an empty stored state for a seat the session does not have yet.</summary>
        /// <returns>The new seat's stored state.</returns>
        Seat.IMemento NewSeat();
    }

    /// <inheritdoc />
    protected override void SnapshotCore(IMemento memento)
    {
        Guard.NotNull(memento);
        memento.Title = Title;
        memento.Capacity = Capacity;
        memento.Status = Status;
        memento.Format = Format;
        memento.Price = Price;
        memento.Schedule = Schedule;
        MementoCollections.Sync(memento.Speakers, _speakers, memento.NewSpeaker);
        MementoCollections.Sync(memento.Seats, _seats, memento.NewSeat);
    }

    /// <inheritdoc />
    protected override void RestoreCore(IMemento memento)
    {
        Guard.NotNull(memento);
        Title = memento.Title;
        Capacity = memento.Capacity;
        Status = memento.Status;
        Format = memento.Format;
        Price = memento.Price;
        Schedule = memento.Schedule;
        _speakers.AddRange(memento.Speakers.Select(Speaker.Restore));
        _seats.AddRange(memento.Seats.Select(Seat.Restore));
    }
}
