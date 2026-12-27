using Microsoft.AspNetCore.Http.HttpResults;
using ParityApp.Probes;
using YAF.Application;
using YAF.Http.MinimalApis;

namespace ParityApp.MinimalApis.Endpoints;

/// <summary><c>POST /probes/validation</c>: a request refused with one error per invalid member.</summary>
internal sealed class ValidationProbeEndpoint : IEndpoint
{
    /// <inheritdoc />
    public static void Map(IEndpointRouteBuilder routes) => routes.MapYafPost<ValidationProbe>("/probes/validation", HandleAsync);

    /// <summary>Sends the body, which is the probe. Answers <c>204 No Content</c>, or the validation problem naming each target.</summary>
    private static async Task<Results<NoContent, ProblemHttpResult>> HandleAsync(
        ValidationProbe probe, IDispatcher dispatcher, HttpContext httpContext, CancellationToken ct)
        => (await dispatcher.SendAsync(probe, ct).ConfigureAwait(false)).ToHttpResult(httpContext);
}
