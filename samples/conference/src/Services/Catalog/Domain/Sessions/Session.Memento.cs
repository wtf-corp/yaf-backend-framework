using YAF.Core;
using YAF.Core.Classification;
using YAF.Domain.Mementos;
using YAF.Domain.ValueObjects;

namespace YAF.Samples.Conference.Catalog.Domain.Sessions;

public sealed partial class Session
{
    /// <summary>
    /// The stored state of a session, implemented by the data class of the service's infrastructure. It holds no personal data, so it
    /// names no data subject.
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
    }
}
