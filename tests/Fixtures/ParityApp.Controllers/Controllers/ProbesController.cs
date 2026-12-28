using Microsoft.AspNetCore.Mvc;
using ParityApp.Probes;
using YAF.Application;
using YAF.Http.Controllers;

namespace ParityApp.Controllers.Controllers;

/// <summary>
/// <c>/probes</c>: one route per error kind, each failing with its kind's error, a request refused by its validator, one that needs a
/// permission, and the one route a caller reaches without a token.
/// </summary>
[Route("probes")]
internal sealed class ProbesController(IDispatcher dispatcher) : YafControllerBase(dispatcher)
{
    /// <summary><c>POST /probes/unauthenticated</c>: answers with the problem of its error kind.</summary>
    [HttpPost("unauthenticated")]
    public Task<IActionResult> Unauthenticated(CancellationToken ct) => Send(new UnauthenticatedProbe(), ct);

    /// <summary><c>POST /probes/forbidden</c>: answers with the problem of its error kind.</summary>
    [HttpPost("forbidden")]
    public Task<IActionResult> Forbidden(CancellationToken ct) => Send(new ForbiddenProbe(), ct);

    /// <summary><c>POST /probes/not-found</c>: answers with the problem of its error kind.</summary>
    [HttpPost("not-found")]
    public Task<IActionResult> NotFound(CancellationToken ct) => Send(new NotFoundProbe(), ct);

    /// <summary><c>POST /probes/conflict</c>: answers with the problem of its error kind.</summary>
    [HttpPost("conflict")]
    public Task<IActionResult> Conflict(CancellationToken ct) => Send(new ConflictProbe(), ct);

    /// <summary><c>POST /probes/precondition-failed</c>: answers with the problem of its error kind.</summary>
    [HttpPost("precondition-failed")]
    public Task<IActionResult> PreconditionFailed(CancellationToken ct) => Send(new PreconditionFailedProbe(), ct);

    /// <summary><c>POST /probes/rate-limited</c>: answers with the problem of its error kind.</summary>
    [HttpPost("rate-limited")]
    public Task<IActionResult> RateLimited(CancellationToken ct) => Send(new RateLimitedProbe(), ct);

    /// <summary><c>POST /probes/unavailable</c>: answers with the problem of its error kind.</summary>
    [HttpPost("unavailable")]
    public Task<IActionResult> Unavailable(CancellationToken ct) => Send(new UnavailableProbe(), ct);

    /// <summary><c>POST /probes/failure</c>: answers with the problem of its error kind.</summary>
    [HttpPost("failure")]
    public Task<IActionResult> Failure(CancellationToken ct) => Send(new FailureProbe(), ct);

    /// <summary>
    /// <c>POST /probes/validation</c>: sends the body, which is the probe. Answers <c>204 No Content</c>, or the validation problem naming
    /// each target.
    /// </summary>
    [HttpPost("validation")]
    public Task<IActionResult> Validation(ValidationProbe probe, CancellationToken ct) => Send(probe, ct);

    /// <summary>
    /// <c>POST /probes/permission</c>: sends the body, which is the probe, after the edge checked the permission. Answers
    /// <c>204 No Content</c>, or a problem.
    /// </summary>
    [HttpPost("permission")]
    public Task<IActionResult> Permission(PermissionProbe probe, CancellationToken ct) => Send(probe, ct);

    /// <summary><c>GET /probes/anonymous</c>: the one route a caller reaches without a token. Answers <c>204 No Content</c>.</summary>
    [HttpGet("anonymous")]
    public Task<IActionResult> Anonymous(CancellationToken ct) => Send(new AnonymousProbe(), ct);
}
