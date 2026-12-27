using YAF.Application;
using YAF.Application.Authorization;
using YAF.Application.Errors;
using YAF.Application.Pipeline;
using YAF.Core.Classification;
using YAF.Core.Results;
using YAF.Domain;

namespace ParityApp.Items;

// Replaces an item's name and description; the hosts take Expected from If-Match, which they require (08 §3 Concurrency).
[RequiresIfMatch]
[UserScoped]
public sealed record ReplaceItemCommand(ItemId Id, [property: PublicData] string Name, [property: PublicData] string? Description, AggregateVersion Expected)
    : ICommand<Result>
{
    internal sealed class Handler(ItemRepository items) : IRequestHandler<ReplaceItemCommand, Result>
    {
        public async ValueTask<Result> HandleAsync(ReplaceItemCommand request, CancellationToken ct)
        {
            var item = await items.FindAsync(request.Id, ct).ConfigureAwait(false);
            if (item is null)
            {
                return ItemErrors.NotFound.ToError();
            }

            if (!item.Version.Matches(request.Expected))
            {
                return ApplicationErrors.VersionMismatch.ToError();
            }

            item.Change(request.Name, request.Description);
            await items.UpdateAsync(item, ct).ConfigureAwait(false);
            return Result.Success();
        }
    }
}
