using YAF.Application;
using YAF.Core.Results;

namespace YAF.Samples.Conference.Registrations.Application.Sessions.RefreshSessionSummary;

/// <summary>Inserts or updates the summary of the session; the unit of work stores it.</summary>
internal sealed class RefreshSessionSummaryHandler(ISessionSummaries summaries) : IRequestHandler<RefreshSessionSummaryCommand, Result>
{
    public async ValueTask<Result> HandleAsync(RefreshSessionSummaryCommand request, CancellationToken ct)
    {
        await summaries.UpsertAsync(request.Summary, ct).ConfigureAwait(false);
        return Result.Success();
    }
}
