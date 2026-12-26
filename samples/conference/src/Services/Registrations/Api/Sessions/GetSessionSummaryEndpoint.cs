using Microsoft.AspNetCore.Http.HttpResults;
using YAF.Application;
using YAF.Http.MinimalApis;
using YAF.Samples.Conference.Registrations.Application.Sessions;
using YAF.Samples.Conference.Registrations.Application.Sessions.GetSessionSummary;
using YAF.Samples.Conference.Registrations.Domain.Registrations;

namespace YAF.Samples.Conference.Registrations.Api.Sessions;

/// <summary><c>GET /api/v1/session-summaries/{id}</c>: reads the summary Registrations keeps of one session.</summary>
internal sealed class GetSessionSummaryEndpoint : IEndpoint
{
    /// <inheritdoc />
    public static void Map(IEndpointRouteBuilder routes) =>
        routes.MapYafGet<GetSessionSummaryQuery>("/api/v1/session-summaries/{id}", HandleAsync).WithName("GetSessionSummary");

    /// <summary>Reads the summary of the session with the id. Answers <c>200 OK</c> with the summary, or a <c>404</c> problem document.</summary>
    private static async Task<Results<Ok<SessionSummary>, StatusCodeHttpResult, ProblemHttpResult>> HandleAsync(
        SessionId id, IDispatcher dispatcher, HttpContext httpContext, CancellationToken ct)
        => (await dispatcher.SendAsync(new GetSessionSummaryQuery(id), ct).ConfigureAwait(false)).ToHttpResult(httpContext);
}
