using Microsoft.AspNetCore.Http.HttpResults;
using ParityApp.Probes;
using YAF.Application;
using YAF.Core.Results;
using YAF.Http.MinimalApis;

namespace ParityApp.MinimalApis.Endpoints;

/// <summary><c>POST /probes/{kind}</c>: one route per error kind, each failing with its kind's error.</summary>
internal sealed class ErrorProbesEndpoint : IEndpoint
{
    /// <inheritdoc />
    public static void Map(IEndpointRouteBuilder routes)
    {
        routes.MapYafPost<UnauthenticatedProbe>("/probes/unauthenticated", SendAsync<UnauthenticatedProbe>);
        routes.MapYafPost<ForbiddenProbe>("/probes/forbidden", SendAsync<ForbiddenProbe>);
        routes.MapYafPost<NotFoundProbe>("/probes/not-found", SendAsync<NotFoundProbe>);
        routes.MapYafPost<ConflictProbe>("/probes/conflict", SendAsync<ConflictProbe>);
        routes.MapYafPost<PreconditionFailedProbe>("/probes/precondition-failed", SendAsync<PreconditionFailedProbe>);
        routes.MapYafPost<RateLimitedProbe>("/probes/rate-limited", SendAsync<RateLimitedProbe>);
        routes.MapYafPost<UnavailableProbe>("/probes/unavailable", SendAsync<UnavailableProbe>);
        routes.MapYafPost<FailureProbe>("/probes/failure", SendAsync<FailureProbe>);
    }

    /// <summary>Sends the probe, which has no input. Answers with the problem of its error kind.</summary>
    private static async Task<Results<NoContent, ProblemHttpResult>> SendAsync<TProbe>(
        IDispatcher dispatcher, HttpContext httpContext, CancellationToken ct)
        where TProbe : ICommand<Result>, new()
        => (await dispatcher.SendAsync(new TProbe(), ct).ConfigureAwait(false)).ToHttpResult(httpContext);
}
