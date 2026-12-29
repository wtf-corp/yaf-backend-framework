using YAF.Application;
using YAF.Http.Authorization;
using YAF.Http.MinimalApis;

namespace IntegrationTestApp.Notes;

// A note by id, checked by its request's marker, also with the tenant in its route, which the framework compares with the request's
// tenant; a note announced by the user-scoped command bound from the body, the app's one endpoint with a JSON body; and an export that
// dispatches no request and so declares its permission by hand.
internal sealed class NoteEndpoints : IEndpoint
{
    public static void Map(IEndpointRouteBuilder routes)
    {
        routes.MapYafGet<GetNoteQuery>("/notes/{id:guid}", static async (Guid id, IDispatcher dispatcher, HttpContext http, CancellationToken ct) =>
            (await dispatcher.SendAsync(new GetNoteQuery(id), ct).ConfigureAwait(false)).ToHttpResult(http));
        routes.MapYafGet<GetNoteQuery>("/tenants/{tenantId:guid}/notes/{id:guid}", static async (Guid id, IDispatcher dispatcher, HttpContext http, CancellationToken ct) =>
            (await dispatcher.SendAsync(new GetNoteQuery(id), ct).ConfigureAwait(false)).ToHttpResult(http));
        routes.MapYafPost<AddNoteCommand>("/notes", static async (AddNoteCommand command, IDispatcher dispatcher, HttpContext http, CancellationToken ct) =>
            (await dispatcher.SendAsync(command, ct).ConfigureAwait(false)).ToHttpResult(http));
        routes.MapGet("/notes/export", [RequirePermission("notes", "export")] static () => TypedResults.Ok());
    }
}
