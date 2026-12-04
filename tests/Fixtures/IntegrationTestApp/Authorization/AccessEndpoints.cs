using YAF.Application;
using YAF.Http.MinimalApis;

namespace IntegrationTestApp.Authorization;

// The user-scoped and the anonymous request, mapped by their markers, and an endpoint that declares nothing, which UseYafHttp refuses.
// /context/open lets anonymous callers through to the user-scoped request, the fault the authorization inventory reports.
internal sealed class AccessEndpoints : IEndpoint
{
    public static void Map(IEndpointRouteBuilder routes)
    {
        routes.MapYafGet<GetContextQuery>("/context", static async (IDispatcher dispatcher, HttpContext http, CancellationToken ct) =>
            (await dispatcher.SendAsync(new GetContextQuery(), ct).ConfigureAwait(false)).ToHttpResult(http));
        routes.MapYafGet<GetContextQuery>("/context/open", static async (IDispatcher dispatcher, HttpContext http, CancellationToken ct) =>
            (await dispatcher.SendAsync(new GetContextQuery(), ct).ConfigureAwait(false)).ToHttpResult(http)).AllowAnonymous();
        routes.MapYafGet<GetStatusQuery>("/status", static async (IDispatcher dispatcher, HttpContext http, CancellationToken ct) =>
            (await dispatcher.SendAsync(new GetStatusQuery(), ct).ConfigureAwait(false)).ToHttpResult(http));
        routes.MapGet("/undeclared", static () => TypedResults.Ok());
    }
}
