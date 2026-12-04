using YAF.Application;
using YAF.Core.Results;

namespace YAF.Samples.Conference.Catalog.Application.Sessions.GetPublicProgramme;

/// <summary>
/// Reads one page of published sessions from the read model, asking for one more than the page holds to know whether more follow. The
/// query transaction around it, with the request's tenant set, is the pipeline's (04 §3).
/// </summary>
#region query-handler
internal sealed class GetPublicProgrammeHandler(ISessionReadModel sessions)
    : IRequestHandler<GetPublicProgrammeQuery, Result<GetPublicProgrammeResponse>>
{
    public async ValueTask<Result<GetPublicProgrammeResponse>> HandleAsync(GetPublicProgrammeQuery request, CancellationToken ct)
    {
        var offset = Math.Max(0, request.Offset);
        var limit = Math.Clamp(request.Limit, 1, GetPublicProgrammeQuery.MaxLimit);
        var page = await sessions.ListPublishedAsync(offset, limit + 1, ct).ConfigureAwait(false);
        return new GetPublicProgrammeResponse([.. page.Take(limit)], page.Count > limit);
    }
}
#endregion
