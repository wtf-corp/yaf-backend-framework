using YAF.Persistence.EfCore;

namespace ParityApp.Items;

// The table of the aggregate Item; the generator emits its members.
[MementoData]
internal sealed partial class ItemData : Item.IMemento;
