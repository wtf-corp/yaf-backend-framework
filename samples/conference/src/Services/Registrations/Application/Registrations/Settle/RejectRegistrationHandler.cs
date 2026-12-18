using YAF.Application;
using YAF.Core.Results;
using YAF.Samples.Conference.Registrations.Domain.Registrations;

namespace YAF.Samples.Conference.Registrations.Application.Registrations.Settle;

/// <summary>
/// Rejects the registration with the reason and stores it again; the unit of work saves it. A registration the lifecycle no longer lets
/// reject is left as it is.
/// </summary>
internal sealed class RejectRegistrationHandler(IRegistrationRepository registrations) : IRequestHandler<RejectRegistrationCommand, Result>
{
    public async ValueTask<Result> HandleAsync(RejectRegistrationCommand request, CancellationToken ct)
    {
        var registration = await registrations.FindAsync(request.Id, ct).ConfigureAwait(false);
        if (registration is null)
        {
            return Registration.Errors.NotFound;
        }

        if (!Registration.Lifecycle.PermittedTriggers(registration.Status).Contains(RegistrationTrigger.Reject))
        {
            return Result.Success();
        }

        var rejected = registration.Reject(request.Reason);
        if (rejected.IsFailure)
        {
            return rejected;
        }

        await registrations.UpdateAsync(registration, ct).ConfigureAwait(false);
        return Result.Success();
    }
}
