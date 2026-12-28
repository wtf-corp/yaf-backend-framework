using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using ParityApp.Items;
using YAF.Application;
using YAF.Core.Classification;
using YAF.Http.Concurrency;
using YAF.Http.MinimalApis;

namespace ParityApp.MinimalApis.Endpoints;

/// <summary><c>PUT /items/{id}</c>: replaces an item at the version of its <c>If-Match</c>.</summary>
internal sealed class ReplaceItemEndpoint : IEndpoint
{
    /// <inheritdoc />
    public static void Map(IEndpointRouteBuilder routes) => routes.MapYafPut<ReplaceItemCommand>("/items/{id}", HandleAsync);

    /// <summary>
    /// Replaces the item's name and description with the body's, if its version is the one of <c>If-Match</c>. Answers
    /// <c>204 No Content</c>, or a problem.
    /// </summary>
    private static async Task<Results<NoContent, ProblemHttpResult>> HandleAsync(
        ItemId id, [FromHeader(Name = "If-Match")] IfMatch ifMatch, Body body, IDispatcher dispatcher, HttpContext httpContext, CancellationToken ct)
        => (await dispatcher.SendAsync(new ReplaceItemCommand(id, body.Name, body.Description, ifMatch.Version), ct).ConfigureAwait(false))
            .ToHttpResult(httpContext);

    /// <summary>The body of the request: the item's new name and description.</summary>
    internal sealed record Body([property: PublicData] string Name, [property: PublicData] string? Description);
}
