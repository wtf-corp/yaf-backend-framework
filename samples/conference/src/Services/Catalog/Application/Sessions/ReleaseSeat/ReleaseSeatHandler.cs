using YAF.Application;
using YAF.Core.Results;
using YAF.Samples.Conference.Catalog.Domain.Sessions;

namespace YAF.Samples.Conference.Catalog.Application.Sessions.ReleaseSeat;

/// <summary>
/// Releases the seat. A session that is not there, or a registration without a seat, has nothing to release, and the command succeeds
/// without storing anything, so that the session keeps its version. Nothing is published: Registrations does not wait for an answer.
/// </summary>
internal sealed class ReleaseSeatHandler(ISessionRepository sessions) : IRequestHandler<ReleaseSeatCommand, Result>
{
    public async ValueTask<Result> HandleAsync(ReleaseSeatCommand request, CancellationToken ct)
    {
        var session = await sessions.FindAsync(request.SessionId, ct).ConfigureAwait(false);
        if (session?.ReleaseSeat(request.RegistrationId) == true)
        {
            await sessions.UpdateAsync(session, ct).ConfigureAwait(false);
        }

        return Result.Success();
    }
}
