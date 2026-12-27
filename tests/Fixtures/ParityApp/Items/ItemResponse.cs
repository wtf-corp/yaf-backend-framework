using YAF.Application;
using YAF.Core.Classification;
using YAF.Domain;

namespace ParityApp.Items;

// An item as GetItemQuery and ListItemsQuery return it; its version is the ETag of the GET.
public sealed record ItemResponse(ItemId Id, [property: PublicData] string Name, [property: PublicData] string? Description, AggregateVersion Version)
    : IVersionedResponse
{
    internal static ItemResponse From(ItemData data) =>
        new(ItemId.From(data.Id), data.Name, data.Description, AggregateVersion.From(data.Version));
}
