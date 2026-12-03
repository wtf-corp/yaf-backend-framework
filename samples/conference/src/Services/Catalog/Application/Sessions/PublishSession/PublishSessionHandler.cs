using YAF.Application;
using YAF.Core.Results;
using YAF.Samples.Conference.Catalog.Domain.Sessions;

namespace YAF.Samples.Conference.Catalog.Application.Sessions.PublishSession;

/// <summary>Loads the session, publishes it and stores it again; the unit of work saves it.</summary>
#region command-handler
internal sealed class PublishSessionHandler(ISessionRepository sessions) : IRequestHandler<PublishSessionCommand, Result>
{
    public async ValueTask<Result> HandleAsync(PublishSessionCommand request, CancellationToken ct)
    {
        var session = await sessions.FindAsync(request.Id, ct).ConfigureAwait(false);
        if (session is null)
        {
            return Session.Errors.NotFound;
        }

        var published = session.Publish();
        if (published.IsFailure)
        {
            return published;
        }

        await sessions.UpdateAsync(session, ct).ConfigureAwait(false);
        return Result.Success();
    }
}
#endregion
