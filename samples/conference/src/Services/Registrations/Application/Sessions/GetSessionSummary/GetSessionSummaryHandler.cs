using YAF.Application;
using YAF.Core.Results;

namespace YAF.Samples.Conference.Registrations.Application.Sessions.GetSessionSummary;

/// <summary>Reads the session's summary from the read model; the query transaction around it is the pipeline's (04 §3).</summary>
internal sealed class GetSessionSummaryHandler(ISessionSummaryReadModel summaries)
    : IRequestHandler<GetSessionSummaryQuery, Result<SessionSummary>>
{
    public async ValueTask<Result<SessionSummary>> HandleAsync(GetSessionSummaryQuery request, CancellationToken ct)
    {
        var summary = await summaries.GetAsync(request.Id, ct).ConfigureAwait(false);
        return summary is null ? SessionSummary.Errors.NotFound : summary;
    }
}
