using Microsoft.AspNetCore.Http.HttpResults;
using ParityApp.Items;
using YAF.Application;
using YAF.Http.MinimalApis;

namespace ParityApp.MinimalApis.Endpoints;

/// <summary><c>POST /submissions</c>: creates an item under the caller's <c>Idempotency-Key</c>.</summary>
internal sealed class SubmitItemEndpoint : IEndpoint
{
    /// <inheritdoc />
    public static void Map(IEndpointRouteBuilder routes) => routes.MapYafPost<SubmitItemCommand>("/submissions", HandleAsync);

    /// <summary>
    /// Creates an item from the body, which is the command; a replay of the key answers as the first request did. Answers <c>201 Created</c>
    /// with the item's <c>Location</c>, or a problem.
    /// </summary>
    private static async Task<Results<Created<ItemCreated>, ProblemHttpResult>> HandleAsync(
        SubmitItemCommand command, IDispatcher dispatcher, HttpContext httpContext, CancellationToken ct)
        => (await dispatcher.SendAsync(command, ct).ConfigureAwait(false))
            .ToCreatedHttpResult(created => new Uri($"/items/{created.Id}", UriKind.Relative), httpContext);
}
