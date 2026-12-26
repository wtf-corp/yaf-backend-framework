using Microsoft.AspNetCore.Http.HttpResults;
using YAF.Application;
using YAF.Http.MinimalApis;
using YAF.Samples.Conference.Catalog.Application.Sessions.GetSession;
using YAF.Samples.Conference.Catalog.Domain.Sessions;

namespace YAF.Samples.Conference.Catalog.Api.Sessions;

/// <summary><c>GET /api/v1/sessions/{id}</c>: reads one session.</summary>
#region get-endpoint
internal sealed class GetSessionEndpoint : IEndpoint
{
    /// <inheritdoc />
    public static void Map(IEndpointRouteBuilder routes) => routes.MapYafGet<GetSessionQuery>("/api/v1/sessions/{id}", HandleAsync).WithName("GetSession");

    /// <summary>Reads the session with the id. Answers <c>200 OK</c> with the session, or a <c>404</c> problem document.</summary>
    private static async Task<Results<Ok<GetSessionResponse>, StatusCodeHttpResult, ProblemHttpResult>> HandleAsync(
        SessionId id, IDispatcher dispatcher, HttpContext httpContext, CancellationToken ct)
        => (await dispatcher.SendAsync(new GetSessionQuery(id), ct).ConfigureAwait(false)).ToHttpResult(httpContext);
}
#endregion
