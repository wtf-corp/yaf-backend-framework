using Microsoft.AspNetCore.Http.HttpResults;
using YAF.Application;
using YAF.Http.MinimalApis;
using YAF.Samples.Conference.Catalog.Application.Sessions.CancelSession;
using YAF.Samples.Conference.Catalog.Domain.Sessions;

namespace YAF.Samples.Conference.Catalog.Api.Sessions;

/// <summary><c>POST /api/v1/sessions/{id}/cancel</c>: cancels a published session.</summary>
internal sealed class CancelSessionEndpoint : IEndpoint
{
    /// <inheritdoc />
    public static void Map(IEndpointRouteBuilder routes) =>
        routes.MapYafPost<CancelSessionCommand>("/api/v1/sessions/{id}/cancel", HandleAsync).WithName("CancelSession");

    /// <summary>
    /// Cancels the published session with the id. Answers <c>204 No Content</c>, or a problem document: <c>404</c> for an unknown session,
    /// <c>409</c> for a draft or a session already cancelled.
    /// </summary>
    private static async Task<Results<NoContent, ProblemHttpResult>> HandleAsync(
        SessionId id, IDispatcher dispatcher, HttpContext httpContext, CancellationToken ct)
        => (await dispatcher.SendAsync(new CancelSessionCommand(id), ct).ConfigureAwait(false)).ToHttpResult(httpContext);
}
