using Microsoft.AspNetCore.Http.HttpResults;
using YAF.Application;
using YAF.Http.MinimalApis;
using YAF.Samples.Conference.Catalog.Application.Sessions.PublishSession;
using YAF.Samples.Conference.Catalog.Domain.Sessions;

namespace YAF.Samples.Conference.Catalog.Api.Sessions;

/// <summary><c>POST /api/v1/sessions/{id}/publish</c>: publishes a draft session.</summary>
#region publish-endpoint
internal sealed class PublishSessionEndpoint : IEndpoint
{
    /// <inheritdoc />
    public static void Map(IEndpointRouteBuilder routes) =>
        routes.MapYafPost<PublishSessionCommand>("/api/v1/sessions/{id}/publish", HandleAsync).WithName("PublishSession");

    /// <summary>
    /// Publishes the session with the id, which makes it visible to everyone. Answers <c>204 No Content</c>, or a problem document:
    /// <c>404</c> for an unknown session, <c>409</c> for one already published.
    /// </summary>
    private static async Task<Results<NoContent, ProblemHttpResult>> HandleAsync(
        SessionId id, IDispatcher dispatcher, HttpContext httpContext, CancellationToken ct)
        => (await dispatcher.SendAsync(new PublishSessionCommand(id), ct).ConfigureAwait(false)).ToHttpResult(httpContext);
}
#endregion
