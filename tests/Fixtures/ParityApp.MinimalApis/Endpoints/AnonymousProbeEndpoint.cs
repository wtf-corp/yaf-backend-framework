using Microsoft.AspNetCore.Http.HttpResults;
using ParityApp.Probes;
using YAF.Application;
using YAF.Http.MinimalApis;

namespace ParityApp.MinimalApis.Endpoints;

/// <summary><c>GET /probes/anonymous</c>: the one route a caller reaches without a token.</summary>
internal sealed class AnonymousProbeEndpoint : IEndpoint
{
    /// <inheritdoc />
    public static void Map(IEndpointRouteBuilder routes) => routes.MapYafGet<AnonymousProbe>("/probes/anonymous", HandleAsync);

    /// <summary>Sends the probe, which has no input. Answers <c>204 No Content</c>.</summary>
    private static async Task<Results<NoContent, ProblemHttpResult>> HandleAsync(
        IDispatcher dispatcher, HttpContext httpContext, CancellationToken ct)
        => (await dispatcher.SendAsync(new AnonymousProbe(), ct).ConfigureAwait(false)).ToHttpResult(httpContext);
}
