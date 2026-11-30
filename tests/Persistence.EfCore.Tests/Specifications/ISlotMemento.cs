using Persistence.EfCore.Tests.Conventions;
using YAF.Domain.Mementos;

namespace Persistence.EfCore.Tests.Specifications;

// The memento interface the translator's specifications are written against.
internal interface ISlotMemento : IAggregateMemento
{
    TicketId Owner { get; set; }

    int Capacity { get; set; }

    int Booked { get; set; }
}
