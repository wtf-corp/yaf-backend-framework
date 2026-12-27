using Microsoft.AspNetCore.Http.HttpResults;
using ParityApp.Items;
using YAF.Application;
using YAF.Http.MinimalApis;

namespace ParityApp.MinimalApis.Endpoints;

/// <summary><c>POST /items</c>: creates an item.</summary>
internal sealed class CreateItemEndpoint : IEndpoint
{
    /// <inheritdoc />
    public static void Map(IEndpointRouteBuilder routes) => routes.MapYafPost<CreateItemCommand>("/items", HandleAsync);

    /// <summary>Creates an item from the body, which is the command. Answers <c>201 Created</c> with its <c>Location</c>, or a problem.</summary>
    private static async Task<Results<Created<ItemCreated>, ProblemHttpResult>> HandleAsync(
        CreateItemCommand command, IDispatcher dispatcher, HttpContext httpContext, CancellationToken ct)
        => (await dispatcher.SendAsync(command, ct).ConfigureAwait(false))
            .ToCreatedHttpResult(created => new Uri($"/items/{created.Id}", UriKind.Relative), httpContext);
}
