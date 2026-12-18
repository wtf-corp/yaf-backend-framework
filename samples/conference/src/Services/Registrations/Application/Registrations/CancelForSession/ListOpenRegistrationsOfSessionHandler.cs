using YAF.Application;
using YAF.Core.Results;
using YAF.Samples.Conference.Registrations.Domain.Registrations;

namespace YAF.Samples.Conference.Registrations.Application.Registrations.CancelForSession;

/// <summary>Lists the open registrations of the session that the caller's tenant can see; none is a success.</summary>
internal sealed class ListOpenRegistrationsOfSessionHandler(IRegistrationRepository registrations)
    : IRequestHandler<ListOpenRegistrationsOfSessionQuery, Result<IReadOnlyList<RegistrationId>>>
{
    public async ValueTask<Result<IReadOnlyList<RegistrationId>>> HandleAsync(ListOpenRegistrationsOfSessionQuery request, CancellationToken ct) =>
        Result<IReadOnlyList<RegistrationId>>.Success(await registrations.ListOpenOfSessionAsync(request.SessionId, ct).ConfigureAwait(false));
}
