using YAF.Application;
using YAF.Application.Authorization;
using YAF.Core.Results;

namespace ParityApp.Items;

// Deletes an item; deleting one that is not there succeeds too, so the hosts answer 204 each time (08 §3 Delete).
[UserScoped]
public sealed record DeleteItemCommand(ItemId Id) : ICommand<Result>
{
    internal sealed class Handler(ItemRepository items) : IRequestHandler<DeleteItemCommand, Result>
    {
        public async ValueTask<Result> HandleAsync(DeleteItemCommand request, CancellationToken ct)
        {
            if (await items.FindAsync(request.Id, ct).ConfigureAwait(false) is { } item)
            {
                await items.RemoveAsync(item, ct).ConfigureAwait(false);
            }

            return Result.Success();
        }
    }
}
