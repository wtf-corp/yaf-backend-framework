using YAF.Persistence.EfCore;

namespace Persistence.EfCore.Tests.Conventions;

// A data class whose typed members are all declared on its unmapped base class.
[SharedAcrossTenants("test fixture")]
internal sealed class ShelfData : ShelvedData<ShelfId>
{
    public Guid Id { get; set; }
}
