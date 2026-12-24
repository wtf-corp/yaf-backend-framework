using Microsoft.AspNetCore.Http.HttpResults;
using YAF.Application;
using YAF.Http.MinimalApis;
using YAF.Samples.Conference.Registrations.Application.Registrations.GetRegistration;
using YAF.Samples.Conference.Registrations.Domain.Registrations;

namespace YAF.Samples.Conference.Registrations.Api.Registrations;

/// <summary><c>GET /api/v1/registrations/{id}</c>: reads one registration.</summary>
internal sealed class GetRegistrationEndpoint : IEndpoint
{
    /// <inheritdoc />
    public static void Map(IEndpointRouteBuilder routes) =>
        routes.MapYafGet<GetRegistrationQuery>("/api/v1/registrations/{id}", HandleAsync).WithName("GetRegistration");

    /// <summary>
    /// Reads the registration with the id, a bare guid string. Answers <c>200 OK</c> with its ids, status and reason, or a <c>404</c> problem
    /// document.
    /// </summary>
    private static async Task<Results<Ok<GetRegistrationResponse>, StatusCodeHttpResult, ProblemHttpResult>> HandleAsync(
        RegistrationId id, IDispatcher dispatcher, HttpContext httpContext, CancellationToken ct)
        => (await dispatcher.SendAsync(new GetRegistrationQuery(id), ct).ConfigureAwait(false)).ToHttpResult(httpContext);
}
