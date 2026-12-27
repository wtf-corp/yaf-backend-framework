using YAF.Core.Classification;
using YAF.Domain;
using YAF.Domain.Mementos;

namespace ParityApp.Items;

// The aggregate of the parity application: a name and a description, under the version that is the ETag of its GET (08 §3).
internal sealed class Item : AggregateRoot<ItemId, Item, Item.IMemento>, IOriginator<Item, Item.IMemento>
{
    private Item(ItemId id, string name, string? description)
        : base(id) => Change(name, description);

    internal interface IMemento : IAggregateMemento
    {
        [PublicData]
        string Name { get; set; }

        [PublicData]
        string? Description { get; set; }
    }

    public string Name { get; private set; } = string.Empty;

    public string? Description { get; private set; }

    public static Item Create(string name, string? description) => new(ItemId.New(), name, description);

    public static Item Restore(IMemento memento)
    {
        var item = new Item(ItemId.From(memento.Id), memento.Name, memento.Description);
        item.RestoreFrom(memento);
        return item;
    }

    public void Change(string name, string? description) => (Name, Description) = (name, description);

    protected override void SnapshotCore(IMemento memento) => (memento.Name, memento.Description) = (Name, Description);

    protected override void RestoreCore(IMemento memento) => Change(memento.Name, memento.Description);
}
