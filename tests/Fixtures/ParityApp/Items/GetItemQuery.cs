using Microsoft.EntityFrameworkCore;
using YAF.Application;
using YAF.Application.Authorization;
using YAF.Core.Results;

namespace ParityApp.Items;

// Reads one item of the request's tenant; an item of another tenant is not there to find.
[UserScoped]
public sealed record GetItemQuery(ItemId Id) : IQuery<Result<ItemResponse>>
{
    internal sealed class Handler(ParityContext db) : IRequestHandler<GetItemQuery, Result<ItemResponse>>
    {
        public async ValueTask<Result<ItemResponse>> HandleAsync(GetItemQuery request, CancellationToken ct)
        {
            var data = await db.Set<ItemData>().SingleOrDefaultAsync(item => item.Id == request.Id.Value, ct).ConfigureAwait(false);
            return data is null ? ItemErrors.NotFound : ItemResponse.From(data);
        }
    }
}
