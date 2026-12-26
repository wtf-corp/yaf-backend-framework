using Microsoft.AspNetCore.Http.HttpResults;
using YAF.Application;
using YAF.Http.MinimalApis;
using YAF.Samples.Conference.Registrations.Application.Attendees.GetAttendee;
using YAF.Samples.Conference.Registrations.Domain.Attendees;

namespace YAF.Samples.Conference.Registrations.Api.Attendees;

/// <summary><c>GET /api/v1/attendees/{id}</c>: reads one attendee.</summary>
internal sealed class GetAttendeeEndpoint : IEndpoint
{
    /// <inheritdoc />
    public static void Map(IEndpointRouteBuilder routes) =>
        routes.MapYafGet<GetAttendeeQuery>("/api/v1/attendees/{id}", HandleAsync).WithName("GetAttendee");

    /// <summary>Reads the attendee with the id. Answers <c>200 OK</c> with the attendee, or a <c>404</c> problem document.</summary>
    private static async Task<Results<Ok<GetAttendeeResponse>, StatusCodeHttpResult, ProblemHttpResult>> HandleAsync(
        AttendeeId id, IDispatcher dispatcher, HttpContext httpContext, CancellationToken ct)
        => (await dispatcher.SendAsync(new GetAttendeeQuery(id), ct).ConfigureAwait(false)).ToHttpResult(httpContext);
}
