using YAF.Application.UnitOfWork;
using YAF.Persistence.EfCore;

namespace ParityApp.Items;

internal sealed class ItemRepository(ParityContext db, IAggregateTracker tracker) : AggregateRepository<Item, ItemId, ItemData, Item.IMemento>(db, tracker)
{
    protected override IQueryable<ItemData> WithChildren(IQueryable<ItemData> source) => source;
}
