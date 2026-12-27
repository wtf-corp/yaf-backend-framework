using YAF.Application;
using YAF.Application.Authorization;
using YAF.Core.Classification;
using YAF.Core.Results;

namespace ParityApp.Items;

// Creates an item; the hosts answer 201 with its Location.
[UserScoped]
public sealed record CreateItemCommand([property: PublicData] string Name, [property: PublicData] string? Description)
    : ICommand<Result<ItemCreated>>
{
    internal sealed class Handler(ItemRepository items) : IRequestHandler<CreateItemCommand, Result<ItemCreated>>
    {
        public async ValueTask<Result<ItemCreated>> HandleAsync(CreateItemCommand request, CancellationToken ct)
        {
            var item = Item.Create(request.Name, request.Description);
            await items.AddAsync(item, ct).ConfigureAwait(false);
            return new ItemCreated(item.Id);
        }
    }
}
