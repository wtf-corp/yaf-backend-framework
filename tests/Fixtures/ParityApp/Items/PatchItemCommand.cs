using YAF.Application;
using YAF.Application.Authorization;
using YAF.Core;
using YAF.Core.Classification;
using YAF.Core.Results;

namespace ParityApp.Items;

// Changes only the members the JSON Merge Patch supplies (08 §3 Update).
[UserScoped]
public sealed record PatchItemCommand(ItemId Id, [property: PublicData] Optional<string> Name, [property: PublicData] Optional<string?> Description)
    : ICommand<Result>
{
    internal sealed class Handler(ItemRepository items) : IRequestHandler<PatchItemCommand, Result>
    {
        public async ValueTask<Result> HandleAsync(PatchItemCommand request, CancellationToken ct)
        {
            var item = await items.FindAsync(request.Id, ct).ConfigureAwait(false);
            if (item is null)
            {
                return ItemErrors.NotFound.ToError();
            }

            item.Change(request.Name.HasValue ? request.Name.Value : item.Name, request.Description.HasValue ? request.Description.Value : item.Description);
            await items.UpdateAsync(item, ct).ConfigureAwait(false);
            return Result.Success();
        }
    }
}
