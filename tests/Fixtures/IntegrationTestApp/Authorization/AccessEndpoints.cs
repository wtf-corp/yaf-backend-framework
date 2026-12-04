using YAF.Application;
using YAF.Http.MinimalApis;

namespace IntegrationTestApp.Authorization;

// The user-scoped and the anonymous request, mapped by their markers, and an endpoint that declares nothing, which UseYafHttp refuses.
internal sealed class AccessEndpoints : IEndpoint
{
    public static void Map(IEndpointRouteBuilder routes)
    {
        routes.MapYafGet<GetContextQuery>("/context", static async (IDispatcher dispatcher, HttpContext http, CancellationToken ct) =>
            (await dispatcher.SendAsync(new GetContextQuery(), ct).ConfigureAwait(false)).ToHttpResult(http));
        routes.MapYafGet<GetStatusQuery>("/status", static async (IDispatcher dispatcher, HttpContext http, CancellationToken ct) =>
            (await dispatcher.SendAsync(new GetStatusQuery(), ct).ConfigureAwait(false)).ToHttpResult(http));
        routes.MapGet("/undeclared", static () => TypedResults.Ok());
    }
}
