using Microsoft.AspNetCore.Http.HttpResults;
using ParityApp.Items;
using YAF.Application;
using YAF.Http.MinimalApis;

namespace ParityApp.MinimalApis.Endpoints;

/// <summary><c>GET /items/{id}</c>: reads one item.</summary>
internal sealed class GetItemEndpoint : IEndpoint
{
    /// <inheritdoc />
    public static void Map(IEndpointRouteBuilder routes) => routes.MapYafGet<GetItemQuery>("/items/{id}", HandleAsync);

    /// <summary>
    /// Reads the item with the id. Answers <c>200 OK</c> with the item and its <c>ETag</c>, <c>304</c> to an <c>If-None-Match</c> that holds
    /// the tag, or a problem.
    /// </summary>
    private static async Task<Results<Ok<ItemResponse>, StatusCodeHttpResult, ProblemHttpResult>> HandleAsync(
        ItemId id, IDispatcher dispatcher, HttpContext httpContext, CancellationToken ct)
        => (await dispatcher.SendAsync(new GetItemQuery(id), ct).ConfigureAwait(false)).ToHttpResult(httpContext);
}
