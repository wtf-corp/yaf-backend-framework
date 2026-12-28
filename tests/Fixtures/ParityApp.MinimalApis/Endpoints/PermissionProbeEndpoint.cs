using Microsoft.AspNetCore.Http.HttpResults;
using ParityApp.Probes;
using YAF.Application;
using YAF.Http.MinimalApis;

namespace ParityApp.MinimalApis.Endpoints;

/// <summary><c>POST /probes/permission</c>: a request that needs a permission, checked at the edge before the body is bound.</summary>
internal sealed class PermissionProbeEndpoint : IEndpoint
{
    /// <inheritdoc />
    public static void Map(IEndpointRouteBuilder routes) => routes.MapYafPost<PermissionProbe>("/probes/permission", HandleAsync);

    /// <summary>Sends the body, which is the probe. Answers <c>204 No Content</c>, or a problem.</summary>
    private static async Task<Results<NoContent, ProblemHttpResult>> HandleAsync(
        PermissionProbe probe, IDispatcher dispatcher, HttpContext httpContext, CancellationToken ct)
        => (await dispatcher.SendAsync(probe, ct).ConfigureAwait(false)).ToHttpResult(httpContext);
}
