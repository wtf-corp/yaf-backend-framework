using Microsoft.AspNetCore.Http.HttpResults;
using YAF.Application;
using YAF.Http.MinimalApis;
using YAF.Samples.Conference.Catalog.Application.Sessions.ListSpeakers;
using YAF.Samples.Conference.Catalog.Domain.Sessions;

namespace YAF.Samples.Conference.Catalog.Api.Sessions;

/// <summary><c>GET /api/v1/sessions/{id}/speakers</c>: lists a session's speakers by family name.</summary>
#region list-speakers-endpoint
internal sealed class ListSpeakersEndpoint : IEndpoint
{
    /// <summary>The page size when the request names none.</summary>
    private const int DefaultLimit = 20;

    /// <inheritdoc />
    public static void Map(IEndpointRouteBuilder routes) =>
        routes.MapYafGet<ListSpeakersQuery>("/api/v1/sessions/{id}/speakers", HandleAsync).WithName("ListSpeakers");

    /// <summary>
    /// Reads one page of the speakers of the session with the id, from <paramref name="offset"/> on and at most <paramref name="limit"/> of
    /// them. Answers <c>200 OK</c> with the page, or a problem document: <c>404</c> for a session the caller cannot see.
    /// </summary>
    private static async Task<Results<Ok<ListSpeakersResponse>, StatusCodeHttpResult, ProblemHttpResult>> HandleAsync(
        SessionId id, IDispatcher dispatcher, HttpContext httpContext, CancellationToken ct, int offset = 0, int limit = DefaultLimit)
        => (await dispatcher.SendAsync(new ListSpeakersQuery(id, offset, limit), ct).ConfigureAwait(false)).ToHttpResult(httpContext);
}
#endregion
