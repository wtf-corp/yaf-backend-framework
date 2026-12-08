using YAF.Application;
using YAF.Core.Results;
using YAF.Samples.Conference.Catalog.Domain.Sessions;

namespace YAF.Samples.Conference.Catalog.Application.Sessions.ListSpeakers;

/// <summary>
/// Reads one page of the session's speakers from the read model, asking for one more than the page holds to know whether more follow. The
/// query transaction around it, with the request's tenant set, is the pipeline's (04 §3).
/// </summary>
#region query-handler
internal sealed class ListSpeakersHandler(ISessionReadModel sessions)
    : IRequestHandler<ListSpeakersQuery, Result<ListSpeakersResponse>>
{
    public async ValueTask<Result<ListSpeakersResponse>> HandleAsync(ListSpeakersQuery request, CancellationToken ct)
    {
        var offset = Math.Max(0, request.Offset);
        var limit = Math.Clamp(request.Limit, 1, ListSpeakersQuery.MaxLimit);
        var page = await sessions.ListSpeakersAsync(request.SessionId, offset, limit + 1, ct).ConfigureAwait(false);
        return page is null ? Session.Errors.NotFound : new ListSpeakersResponse([.. page.Take(limit)], page.Count > limit);
    }
}
#endregion
