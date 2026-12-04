using Microsoft.AspNetCore.Http.HttpResults;
using YAF.Application;
using YAF.Http.MinimalApis;
using YAF.Samples.Conference.Catalog.Application.Sessions.CreateSession;

namespace YAF.Samples.Conference.Catalog.Api.Sessions;

/// <summary><c>POST /api/v1/sessions</c>: creates a draft session.</summary>
#region create-endpoint
internal sealed class CreateSessionEndpoint : IEndpoint
{
    /// <inheritdoc />
    public static void Map(IEndpointRouteBuilder routes) => routes.MapYafPost<CreateSessionCommand>("/api/v1/sessions", HandleAsync).WithName("CreateSession");

    /// <summary>
    /// Creates a draft session from the body, which is the command itself (04 §2). Answers <c>201 Created</c> with the session's
    /// <c>Location</c> and its id, or a problem document.
    /// </summary>
    private static async Task<Results<Created<CreateSessionResponse>, ProblemHttpResult>> HandleAsync(
        CreateSessionCommand command, IDispatcher dispatcher, HttpContext httpContext, CancellationToken ct)
        => (await dispatcher.SendAsync(command, ct).ConfigureAwait(false))
            .ToCreatedHttpResult(session => new Uri($"/api/v1/sessions/{session.Id}", UriKind.Relative), httpContext);
}
#endregion
