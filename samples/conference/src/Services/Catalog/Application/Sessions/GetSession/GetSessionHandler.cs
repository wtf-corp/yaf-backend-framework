using YAF.Application;
using YAF.Core.Results;
using YAF.Samples.Conference.Catalog.Domain.Sessions;

namespace YAF.Samples.Conference.Catalog.Application.Sessions.GetSession;

/// <summary>Reads the session from the read model; the query transaction around it is the pipeline's (04 §3).</summary>
#region query-handler
internal sealed class GetSessionHandler(ISessionReadModel sessions)
    : IRequestHandler<GetSessionQuery, Result<GetSessionResponse>>
{
    public async ValueTask<Result<GetSessionResponse>> HandleAsync(GetSessionQuery request, CancellationToken ct)
    {
        var session = await sessions.GetAsync(request.Id, ct).ConfigureAwait(false);
        return session is null ? Session.Errors.NotFound : session;
    }
}
#endregion
