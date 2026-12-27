using YAF.Application;
using YAF.Application.Authorization;
using YAF.Application.Pipeline;
using YAF.Core.Classification;
using YAF.Core.Results;

namespace ParityApp.Items;

// Creates an item under the caller's Idempotency-Key: a replay answers from the stored result without a second item (04 §6).
[Idempotent]
[UserScoped]
public sealed record SubmitItemCommand([property: PublicData] string Name) : ICommand<Result<ItemCreated>>
{
    internal sealed class Handler(ItemRepository items) : IRequestHandler<SubmitItemCommand, Result<ItemCreated>>
    {
        public async ValueTask<Result<ItemCreated>> HandleAsync(SubmitItemCommand request, CancellationToken ct)
        {
            var item = Item.Create(request.Name, description: null);
            await items.AddAsync(item, ct).ConfigureAwait(false);
            return new ItemCreated(item.Id);
        }
    }
}
