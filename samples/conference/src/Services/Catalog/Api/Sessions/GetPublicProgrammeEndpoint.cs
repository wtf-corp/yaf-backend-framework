using Microsoft.AspNetCore.Http.HttpResults;
using YAF.Application;
using YAF.Http.MinimalApis;
using YAF.Samples.Conference.Catalog.Application.Sessions.GetPublicProgramme;

namespace YAF.Samples.Conference.Catalog.Api.Sessions;

/// <summary>
/// <c>GET /api/v1/programme</c>: the tenant's public programme, which anyone may read without a token. An anonymous caller names the tenant
/// in the header <c>X-Tenant-Id</c> (08 §3).
/// </summary>
#region public-programme-endpoint
internal sealed class GetPublicProgrammeEndpoint : IEndpoint
{
    /// <summary>The page size when the request names none.</summary>
    private const int DefaultLimit = 20;

    /// <inheritdoc />
    public static void Map(IEndpointRouteBuilder routes) =>
        routes.MapYafGet<GetPublicProgrammeQuery>("/api/v1/programme", HandleAsync).WithName("GetPublicProgramme");

    /// <summary>
    /// Reads one page of the published sessions, from <paramref name="offset"/> on and at most <paramref name="limit"/> of them. Answers
    /// <c>200 OK</c> with the page, or a problem document.
    /// </summary>
    private static async Task<Results<Ok<GetPublicProgrammeResponse>, StatusCodeHttpResult, ProblemHttpResult>> HandleAsync(
        IDispatcher dispatcher, HttpContext httpContext, CancellationToken ct, int offset = 0, int limit = DefaultLimit)
        => (await dispatcher.SendAsync(new GetPublicProgrammeQuery(offset, limit), ct).ConfigureAwait(false)).ToHttpResult(httpContext);
}
#endregion
