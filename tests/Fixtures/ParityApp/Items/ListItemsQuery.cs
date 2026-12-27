using Microsoft.Extensions.Options;
using YAF.Application;
using YAF.Application.Authorization;
using YAF.Core.Classification;
using YAF.Core.Results;
using YAF.Persistence.EfCore.Paging;

namespace ParityApp.Items;

// Lists the tenant's items by cursor, sorted by name or createdAt, as the query of [ListQuery(Sort = ["name", "createdAt"])] names them.
[UserScoped]
public sealed record ListItemsQuery([property: PublicData] string? Sort, [property: PublicData] string? After, int? Limit)
    : IQuery<Result<PagedList<ItemResponse>>>
{
    // The default page size; Cursor clamps a larger one to Paging:MaxLimit (05 §3).
    public const int DefaultLimit = 20;

    internal sealed class Handler(ParityContext db, IOptions<PagingOptions> paging) : IRequestHandler<ListItemsQuery, Result<PagedList<ItemResponse>>>
    {
        private static readonly SortMap<ItemData> s_sort = new SortMap<ItemData>(item => item.Id)
            .Add("name", item => item.Name)
            .Add("createdAt", item => item.CreatedAt);

        public async ValueTask<Result<PagedList<ItemResponse>>> HandleAsync(ListItemsQuery request, CancellationToken ct)
        {
            var page = await db.Set<ItemData>()
                .ToCursorListAsync(s_sort, request.Sort, new Cursor(request.After, request.Limit ?? DefaultLimit), paging.Value, ct)
                .ConfigureAwait(false);
            return new PagedList<ItemResponse>([.. page.Items.Select(ItemResponse.From)], page.HasMore, page.NextCursor, page.TotalCount);
        }
    }
}
