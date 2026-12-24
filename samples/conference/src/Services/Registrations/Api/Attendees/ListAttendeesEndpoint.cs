using Microsoft.AspNetCore.Http.HttpResults;
using YAF.Application;
using YAF.Http.MinimalApis;
using YAF.Samples.Conference.Registrations.Application.Attendees.ListAttendees;

namespace YAF.Samples.Conference.Registrations.Api.Attendees;

/// <summary><c>GET /api/v1/attendees</c>: lists the attendees by family name.</summary>
internal sealed class ListAttendeesEndpoint : IEndpoint
{
    /// <summary>The page size when the request names none.</summary>
    private const int DefaultLimit = 20;

    /// <inheritdoc />
    public static void Map(IEndpointRouteBuilder routes) =>
        routes.MapYafGet<ListAttendeesQuery>("/api/v1/attendees", HandleAsync).WithName("ListAttendees");

    /// <summary>
    /// Reads one page of the attendees, from <paramref name="offset"/> on and at most <paramref name="limit"/> of them. Answers
    /// <c>200 OK</c> with the page, or a problem document.
    /// </summary>
    private static async Task<Results<Ok<ListAttendeesResponse>, StatusCodeHttpResult, ProblemHttpResult>> HandleAsync(
        IDispatcher dispatcher, HttpContext httpContext, CancellationToken ct, int offset = 0, int limit = DefaultLimit)
        => (await dispatcher.SendAsync(new ListAttendeesQuery(offset, limit), ct).ConfigureAwait(false)).ToHttpResult(httpContext);
}
