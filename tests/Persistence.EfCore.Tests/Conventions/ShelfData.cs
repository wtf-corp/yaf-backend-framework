namespace Persistence.EfCore.Tests.Conventions;

// A data class whose typed members are all declared on its unmapped base class.
internal sealed class ShelfData : ShelvedData<ShelfId>
{
    public Guid Id { get; set; }
}
