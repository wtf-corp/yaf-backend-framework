using YAF.Application;
using YAF.Application.BusinessEvents;
using YAF.Core.Results;
using YAF.Samples.Conference.Catalog.Domain.Sessions;

namespace YAF.Samples.Conference.Catalog.Application.Sessions.PublishSession;

/// <summary>
/// Loads the session, publishes it, records the business event <c>session.published</c> with the session's id and no other data, and stores
/// the session again; the unit of work saves both, so a refused or rolled-back publication records nothing.
/// </summary>
#region command-handler
internal sealed class PublishSessionHandler(ISessionRepository sessions, IBusinessEventRecorder events)
    : IRequestHandler<PublishSessionCommand, Result>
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

        events.Record(new BusinessEvent("session.published", session.Id));
        await sessions.UpdateAsync(session, ct).ConfigureAwait(false);
        return Result.Success();
    }
}
#endregion
