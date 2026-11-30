using YAF.Application;
using YAF.Core.Results;
using YAF.Domain.ValueObjects;
using YAF.Samples.Conference.Catalog.Domain.Sessions;

namespace YAF.Samples.Conference.Catalog.Application.Sessions.CreateSession;

/// <summary>Creates the session and adds it to the repository; the unit of work stores it.</summary>
#region command-handler
internal sealed class CreateSessionHandler(ISessionRepository sessions)
    : IRequestHandler<CreateSessionCommand, Result<CreateSessionResponse>>
{
    public async ValueTask<Result<CreateSessionResponse>> HandleAsync(CreateSessionCommand request, CancellationToken ct)
    {
        var format = SessionFormat.FromCode(request.Format);
        var currency = Currency.FromCode(request.Currency);
        if (format.IsFailure || currency.IsFailure)
        {
            return format.Errors.Concat(currency.Errors).ToArray();
        }

        var session = Session.Create(SessionId.New(), request.Title, request.Capacity, format.Value, new Money(request.Price, currency.Value));
        if (session.IsFailure)
        {
            return session.Errors.ToArray();
        }

        await sessions.AddAsync(session.Value, ct).ConfigureAwait(false);
        return new CreateSessionResponse(session.Value.Id);
    }
}
#endregion
