using Microsoft.AspNetCore.Http.HttpResults;
using YAF.Application;
using YAF.Http.MinimalApis;
using YAF.Samples.Conference.Registrations.Application.Registrations.SubmitRegistration;

namespace YAF.Samples.Conference.Registrations.Api.Registrations;

/// <summary><c>POST /api/v1/registrations</c>: submits a registration.</summary>
internal sealed class SubmitRegistrationEndpoint : IEndpoint
{
    /// <inheritdoc />
    public static void Map(IEndpointRouteBuilder routes) =>
        routes.MapYafPost<SubmitRegistrationCommand>("/api/v1/registrations", HandleAsync).WithName("SubmitRegistration");

    /// <summary>
    /// Submits a registration from the body, which is the command itself (04 §2), with the attendee's and the session's ids as bare guid
    /// strings. Answers <c>201 Created</c> with the registration's <c>Location</c> and its id, or a problem document.
    /// </summary>
    private static async Task<Results<Created<SubmitRegistrationResponse>, ProblemHttpResult>> HandleAsync(
        SubmitRegistrationCommand command, IDispatcher dispatcher, HttpContext httpContext, CancellationToken ct)
        => (await dispatcher.SendAsync(command, ct).ConfigureAwait(false))
            .ToCreatedHttpResult(registration => new Uri($"/api/v1/registrations/{registration.Id}", UriKind.Relative), httpContext);
}
