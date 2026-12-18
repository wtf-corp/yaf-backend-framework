using YAF.Application;
using YAF.Core.Results;
using YAF.Samples.Conference.Registrations.Domain.Registrations;

namespace YAF.Samples.Conference.Registrations.Application.Registrations.Settle;

/// <summary>
/// Cancels the registration with the reason and stores it again; the unit of work saves it. A registration the lifecycle no longer lets
/// cancel is left as it is, with its first reason.
/// </summary>
internal sealed class CancelRegistrationHandler(IRegistrationRepository registrations) : IRequestHandler<CancelRegistrationCommand, Result>
{
    public async ValueTask<Result> HandleAsync(CancelRegistrationCommand request, CancellationToken ct)
    {
        var registration = await registrations.FindAsync(request.Id, ct).ConfigureAwait(false);
        if (registration is null)
        {
            return Registration.Errors.NotFound;
        }

        if (!Registration.Lifecycle.PermittedTriggers(registration.Status).Contains(RegistrationTrigger.Cancel))
        {
            return Result.Success();
        }

        var cancelled = registration.Cancel(request.Reason);
        if (cancelled.IsFailure)
        {
            return cancelled;
        }

        await registrations.UpdateAsync(registration, ct).ConfigureAwait(false);
        return Result.Success();
    }
}
