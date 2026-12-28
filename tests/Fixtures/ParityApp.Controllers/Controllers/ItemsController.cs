using Microsoft.AspNetCore.Mvc;
using ParityApp.Items;
using YAF.Application;
using YAF.Http.Collections;
using YAF.Http.Concurrency;
using YAF.Http.Controllers;

namespace ParityApp.Controllers.Controllers;

/// <summary><c>/items</c>: creates, lists, reads, replaces, changes and deletes the tenant's items.</summary>
[Route("items")]
internal sealed class ItemsController(IDispatcher dispatcher) : YafControllerBase(dispatcher)
{
    private const string GetItemRoute = "GetItem";

    /// <summary>
    /// <c>POST /items</c>: creates an item from the body, which is the command. Answers <c>201 Created</c> with its <c>Location</c>, or a
    /// problem.
    /// </summary>
    [HttpPost]
    public Task<IActionResult> Create(CreateItemCommand command, CancellationToken ct) =>
        SendCreated(command, GetItemRoute, created => new { id = created.Id }, ct);

    /// <summary>
    /// <c>GET /items</c>: lists one page of items after the cursor <c>after</c>, at most <c>limit</c> of them, in the order of <c>sort</c>.
    /// Answers <c>200 OK</c> with the page, or a problem.
    /// </summary>
    [HttpGet]
    [ListQuery(Sort = ["name", "createdAt"])]
    public Task<IActionResult> List(CancellationToken ct)
    {
        // UseYafHttp accepted the query before the action ran; MVC has no binder for it, so the action reads it as minimal APIs bind it.
        var query = HttpContext.Features.Get<ListQuery>()!;
        var sort = query.Sort.Count == 0 ? null : string.Join(',', query.Sort.Select(key => key.Descending ? "-" + key.Field : key.Field));
        return Send(new ListItemsQuery(sort, query.After, query.Limit), ct);
    }

    /// <summary>
    /// <c>GET /items/{id}</c>: reads the item with the id. Answers <c>200 OK</c> with the item and its <c>ETag</c>, <c>304</c> to an
    /// <c>If-None-Match</c> that holds the tag, or a problem.
    /// </summary>
    [HttpGet("{id}", Name = GetItemRoute)]
    public Task<IActionResult> Get(ItemId id, CancellationToken ct) => Send(new GetItemQuery(id), ct);

    /// <summary>
    /// <c>PUT /items/{id}</c>: replaces the item's name and description with the body's, if its version is the one of <c>If-Match</c>.
    /// Answers <c>204 No Content</c>, or a problem.
    /// </summary>
    [HttpPut("{id}")]
    public Task<IActionResult> Replace(ItemId id, [FromHeader(Name = "If-Match")] IfMatch ifMatch, ReplaceItemBody body, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(body);
        return Send(new ReplaceItemCommand(id, body.Name, body.Description, ifMatch.Version), ct);
    }

    /// <summary><c>PATCH /items/{id}</c>: changes only the members the body supplies. Answers <c>204 No Content</c>, or a problem.</summary>
    [HttpPatch("{id}")]
    public Task<IActionResult> Patch(ItemId id, PatchItemBody body, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(body);
        return Send(new PatchItemCommand(id, body.Name, body.Description), ct);
    }

    /// <summary><c>DELETE /items/{id}</c>: deletes the item with the id, if there is one. Answers <c>204 No Content</c>, or a problem.</summary>
    [HttpDelete("{id}")]
    public Task<IActionResult> Delete(ItemId id, CancellationToken ct) => Send(new DeleteItemCommand(id), ct);
}
