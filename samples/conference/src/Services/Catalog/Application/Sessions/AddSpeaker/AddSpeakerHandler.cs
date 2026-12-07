using YAF.Application;
using YAF.Core.Results;
using YAF.Domain.ValueObjects;
using YAF.Samples.Conference.Catalog.Domain.Sessions;

namespace YAF.Samples.Conference.Catalog.Application.Sessions.AddSpeaker;

/// <summary>Loads the session, adds the speaker and stores the session again; the unit of work saves it.</summary>
#region command-handler
internal sealed class AddSpeakerHandler(ISessionRepository sessions) : IRequestHandler<AddSpeakerCommand, Result<AddSpeakerResponse>>
{
    public async ValueTask<Result<AddSpeakerResponse>> HandleAsync(AddSpeakerCommand request, CancellationToken ct)
    {
        var email = EmailAddress.Create(request.Email);
        if (email.IsFailure)
        {
            return email.Errors.ToArray();
        }

        var session = await sessions.FindAsync(request.SessionId, ct).ConfigureAwait(false);
        if (session is null)
        {
            return Session.Errors.NotFound;
        }

        var speaker = SpeakerId.New();
        var added = session.AddSpeaker(speaker, email.Value, request.GivenName, request.FamilyName);
        if (added.IsFailure)
        {
            return added.Errors.ToArray();
        }

        await sessions.UpdateAsync(session, ct).ConfigureAwait(false);
        return new AddSpeakerResponse(speaker);
    }
}
#endregion
