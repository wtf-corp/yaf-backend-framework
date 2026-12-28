using Microsoft.AspNetCore.Http.HttpResults;
using ParityApp.Items;
using YAF.Application;
using YAF.Http.MinimalApis;

namespace ParityApp.MinimalApis.Endpoints;

/// <summary><c>DELETE /items/{id}</c>: deletes an item.</summary>
internal sealed class DeleteItemEndpoint : IEndpoint
{
    /// <inheritdoc />
    public static void Map(IEndpointRouteBuilder routes) => routes.MapYafDelete<DeleteItemCommand>("/items/{id}", HandleAsync);

    /// <summary>Deletes the item with the id, if there is one. Answers <c>204 No Content</c>, or a problem.</summary>
    private static async Task<Results<NoContent, ProblemHttpResult>> HandleAsync(
        ItemId id, IDispatcher dispatcher, HttpContext httpContext, CancellationToken ct)
        => (await dispatcher.SendAsync(new DeleteItemCommand(id), ct).ConfigureAwait(false)).ToHttpResult(httpContext);
}
