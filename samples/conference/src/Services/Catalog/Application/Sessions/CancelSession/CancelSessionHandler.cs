using YAF.Application;
using YAF.Core.Results;
using YAF.Samples.Conference.Catalog.Domain.Sessions;

namespace YAF.Samples.Conference.Catalog.Application.Sessions.CancelSession;

/// <summary>
/// Loads the session, cancels it and stores it again. The session raises <c>SessionCancelled</c>, whose handler publishes the integration
/// events in the same unit of work, so a refused or rolled-back cancel publishes nothing.
/// </summary>
internal sealed class CancelSessionHandler(ISessionRepository sessions) : IRequestHandler<CancelSessionCommand, Result>
{
    public async ValueTask<Result> HandleAsync(CancelSessionCommand request, CancellationToken ct)
    {
        var session = await sessions.FindAsync(request.Id, ct).ConfigureAwait(false);
        if (session is null)
        {
            return Session.Errors.NotFound;
        }

        var cancelled = session.Cancel();
        if (cancelled.IsFailure)
        {
            return cancelled;
        }

        await sessions.UpdateAsync(session, ct).ConfigureAwait(false);
        return Result.Success();
    }
}
