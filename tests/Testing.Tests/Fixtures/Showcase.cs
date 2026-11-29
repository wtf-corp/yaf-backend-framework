using YAF.Domain.Mementos;
using YAF.Domain.ValueObjects;

namespace Testing.Tests.Fixtures;

// Declares a memento with a member of every type MementoValueFiller fills (02 §5): two of one type, nullable forms and a child collection.
internal static class Showcase
{
    internal interface IMemento : IAggregateMemento, ISoftDeletableMemento, IDataSubjectOwnedMemento
    {
        string Title { get; set; }

        bool Featured { get; set; }

        int Capacity { get; set; }

        int? Waitlist { get; set; }

        DateTimeOffset OpensAt { get; set; }

        DateTimeOffset ClosesAt { get; set; }

        DateOnly Day { get; set; }

        TimeOnly Doors { get; set; }

        TimeSpan Duration { get; set; }

        BookingId FirstBooking { get; set; }

        BookingId? LastBooking { get; set; }

        ShowcaseState State { get; set; }

        ShowcaseState? PreviousState { get; set; }

        ShowcaseTier Tier { get; set; }

        Money Price { get; set; }

        Currency Currency { get; set; }

        Period Slot { get; set; }

        DateRange Dates { get; set; }

        EmailAddress? Contact { get; set; }

        Percentage Discount { get; set; }

        IList<Exhibit.IMemento> Exhibits { get; }

        Exhibit.IMemento NewExhibit();
    }
}
