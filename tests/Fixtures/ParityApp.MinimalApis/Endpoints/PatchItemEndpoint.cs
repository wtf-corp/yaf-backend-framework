using Microsoft.AspNetCore.Http.HttpResults;
using ParityApp.Items;
using YAF.Application;
using YAF.Core;
using YAF.Core.Classification;
using YAF.Http.MinimalApis;

namespace ParityApp.MinimalApis.Endpoints;

/// <summary><c>PATCH /items/{id}</c>: changes the members of an item that a JSON Merge Patch supplies.</summary>
internal sealed class PatchItemEndpoint : IEndpoint
{
    /// <inheritdoc />
    public static void Map(IEndpointRouteBuilder routes) => routes.MapYafPatch<PatchItemCommand>("/items/{id}", HandleAsync);

    /// <summary>Changes only the members the body supplies. Answers <c>204 No Content</c>, or a problem.</summary>
    private static async Task<Results<NoContent, ProblemHttpResult>> HandleAsync(
        ItemId id, Body body, IDispatcher dispatcher, HttpContext httpContext, CancellationToken ct)
        => (await dispatcher.SendAsync(new PatchItemCommand(id, body.Name, body.Description), ct).ConfigureAwait(false)).ToHttpResult(httpContext);

    /// <summary>The body of the request: the members to change, each left out when not supplied.</summary>
    internal sealed record Body([property: PublicData] Optional<string> Name, [property: PublicData] Optional<string?> Description);
}
