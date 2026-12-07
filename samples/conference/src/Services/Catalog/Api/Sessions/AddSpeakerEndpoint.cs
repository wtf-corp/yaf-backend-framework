using Microsoft.AspNetCore.Http.HttpResults;
using YAF.Application;
using YAF.Http.MinimalApis;
using YAF.Samples.Conference.Catalog.Application.Sessions.AddSpeaker;
using YAF.Samples.Conference.Catalog.Domain.Sessions;

namespace YAF.Samples.Conference.Catalog.Api.Sessions;

/// <summary><c>POST /api/v1/sessions/{id}/speakers</c>: adds a speaker to a session.</summary>
#region add-speaker-endpoint
internal sealed class AddSpeakerEndpoint : IEndpoint
{
    /// <inheritdoc />
    public static void Map(IEndpointRouteBuilder routes) =>
        routes.MapYafPost<AddSpeakerCommand>("/api/v1/sessions/{id}/speakers", HandleAsync).WithName("AddSpeaker");

    /// <summary>
    /// Adds the speaker in the body to the session with the id in the route, which wins over any id in the body. Answers
    /// <c>201 Created</c> with the session's speakers as <c>Location</c> and the speaker's id, or a problem document: <c>404</c> for an
    /// unknown session, <c>409</c> for a speaker added twice or one too many.
    /// </summary>
    private static async Task<Results<Created<AddSpeakerResponse>, ProblemHttpResult>> HandleAsync(
        SessionId id, AddSpeakerCommand command, IDispatcher dispatcher, HttpContext httpContext, CancellationToken ct)
        => (await dispatcher.SendAsync(command with { SessionId = id }, ct).ConfigureAwait(false))
            .ToCreatedHttpResult(_ => new Uri($"/api/v1/sessions/{id}/speakers", UriKind.Relative), httpContext);
}
#endregion
