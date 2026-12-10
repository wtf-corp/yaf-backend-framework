using Microsoft.AspNetCore.Http.HttpResults;
using YAF.Application;
using YAF.Http.MinimalApis;
using YAF.Samples.Conference.Registrations.Application.Attendees.RegisterAttendee;

namespace YAF.Samples.Conference.Registrations.Api.Attendees;

/// <summary><c>POST /api/v1/attendees</c>: registers an attendee.</summary>
internal sealed class RegisterAttendeeEndpoint : IEndpoint
{
    /// <inheritdoc />
    public static void Map(IEndpointRouteBuilder routes) =>
        routes.MapYafPost<RegisterAttendeeCommand>("/api/v1/attendees", HandleAsync).WithName("RegisterAttendee");

    /// <summary>
    /// Registers an attendee from the body, which is the command itself (04 §2). Answers <c>201 Created</c> with the attendee's
    /// <c>Location</c> and its id, or a problem document.
    /// </summary>
    private static async Task<Results<Created<RegisterAttendeeResponse>, ProblemHttpResult>> HandleAsync(
        RegisterAttendeeCommand command, IDispatcher dispatcher, HttpContext httpContext, CancellationToken ct)
        => (await dispatcher.SendAsync(command, ct).ConfigureAwait(false))
            .ToCreatedHttpResult(attendee => new Uri($"/api/v1/attendees/{attendee.Id}", UriKind.Relative), httpContext);
}
