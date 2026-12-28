using Microsoft.AspNetCore.Http.HttpResults;
using ParityApp.Items;
using YAF.Application;
using YAF.Http.Collections;
using YAF.Http.MinimalApis;
using YAF.Persistence.EfCore.Paging;

namespace ParityApp.MinimalApis.Endpoints;

/// <summary><c>GET /items</c>: lists the tenant's items by cursor.</summary>
internal sealed class ListItemsEndpoint : IEndpoint
{
    /// <inheritdoc />
    public static void Map(IEndpointRouteBuilder routes) => routes.MapYafGet<ListItemsQuery>("/items", HandleAsync)
        .WithMetadata(new ListQueryAttribute { Sort = ["name", "createdAt"] });

    /// <summary>
    /// Lists one page of items after the cursor <c>after</c>, at most <c>limit</c> of them, in the order of <c>sort</c>. Answers <c>200 OK</c>
    /// with the page, or a problem.
    /// </summary>
    private static async Task<Results<Ok<PagedList<ItemResponse>>, StatusCodeHttpResult, ProblemHttpResult>> HandleAsync(
        ListQuery query, IDispatcher dispatcher, HttpContext httpContext, CancellationToken ct)
    {
        var sort = query.Sort.Count == 0 ? null : string.Join(',', query.Sort.Select(key => key.Descending ? "-" + key.Field : key.Field));
        var page = await dispatcher.SendAsync(new ListItemsQuery(sort, query.After, query.Limit), ct).ConfigureAwait(false);
        return page.ToHttpResult(httpContext);
    }
}
