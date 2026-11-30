using Persistence.EfCore.Tests.Conventions;
using YAF.Persistence.EfCore;

namespace Persistence.EfCore.Tests.Specifications;

// The data class of the translator's tests, written by hand: Booked is implemented explicitly, so it is no property of the class.
internal sealed class SlotData : AggregateData, ISlotMemento
{
    public TicketId Owner { get; set; }

    public int Capacity { get; set; }

    int ISlotMemento.Booked { get; set; }
}
