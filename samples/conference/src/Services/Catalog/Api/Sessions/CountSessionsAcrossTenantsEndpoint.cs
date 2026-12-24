using Microsoft.AspNetCore.Http.HttpResults;
using YAF.Application;
using YAF.Http.MinimalApis;
using YAF.Samples.Conference.Catalog.Application.Sessions.CountSessionsAcrossTenants;

namespace YAF.Samples.Conference.Catalog.Api.Sessions;

/// <summary><c>GET /api/v1/sessions/count-across-tenants</c>: the operator's report of how many sessions all tenants have.</summary>
#region count-across-tenants-endpoint
internal sealed class CountSessionsAcrossTenantsEndpoint : IEndpoint
{
    /// <inheritdoc />
    public static void Map(IEndpointRouteBuilder routes) =>
        routes.MapYafGet<CountSessionsAcrossTenantsQuery>("/api/v1/sessions/count-across-tenants", HandleAsync).WithName("CountSessionsAcrossTenants");

    /// <summary>Counts the sessions of every tenant. Answers <c>200 OK</c> with the count, or a <c>403</c> problem document.</summary>
    private static async Task<Results<Ok<CountSessionsAcrossTenantsResponse>, StatusCodeHttpResult, ProblemHttpResult>> HandleAsync(
        IDispatcher dispatcher, HttpContext httpContext, CancellationToken ct)
        => (await dispatcher.SendAsync(new CountSessionsAcrossTenantsQuery(), ct).ConfigureAwait(false)).ToHttpResult(httpContext);
}
#endregion
