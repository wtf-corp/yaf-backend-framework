using YAF.Application;
using YAF.Core.Results;
using YAF.Samples.Conference.Registrations.Domain.Registrations;

namespace YAF.Samples.Conference.Registrations.Application.Registrations.GetRegistration;

/// <summary>Reads the registration from the read model; the query transaction around it is the pipeline's (04 §3).</summary>
internal sealed class GetRegistrationHandler(IRegistrationReadModel registrations)
    : IRequestHandler<GetRegistrationQuery, Result<GetRegistrationResponse>>
{
    public async ValueTask<Result<GetRegistrationResponse>> HandleAsync(GetRegistrationQuery request, CancellationToken ct)
    {
        var registration = await registrations.GetAsync(request.Id, ct).ConfigureAwait(false);
        return registration is null ? Registration.Errors.NotFound : registration;
    }
}
