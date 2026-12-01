using YAF.Domain.ValueObjects;

namespace Persistence.EfCore.Tests.Conventions;

// An unmapped base class of a data class: not an entity, so its members are mapped on each data class that derives from it.
internal abstract class ShelvedData<TShelf>
    where TShelf : struct
{
    public TShelf Shelf { get; set; }

    public Money Fee { get; set; } = null!;
}
