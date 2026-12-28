using Microsoft.AspNetCore.Mvc;
using ParityApp.Items;
using YAF.Application;
using YAF.Http.Controllers;

namespace ParityApp.Controllers.Controllers;

/// <summary><c>/submissions</c>: creates items under the caller's <c>Idempotency-Key</c>.</summary>
[Route("submissions")]
internal sealed class SubmissionsController(IDispatcher dispatcher) : YafControllerBase(dispatcher)
{
    /// <summary>
    /// <c>POST /submissions</c>: creates an item from the body, which is the command; a replay of the key answers as the first request did.
    /// Answers <c>201 Created</c> with the item's <c>Location</c>, or a problem.
    /// </summary>
    [HttpPost]
    public Task<IActionResult> Submit(SubmitItemCommand command, CancellationToken ct) =>
        SendCreated(command, "GetItem", created => new { id = created.Id }, ct);
}
