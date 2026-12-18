using YAF.Application;
using YAF.Application.BusinessEvents;
using YAF.Core.Results;
using YAF.Samples.Conference.Registrations.Domain.Registrations;

namespace YAF.Samples.Conference.Registrations.Application.Registrations.Settle;

/// <summary>
/// Confirms the registration, records the business event <c>registration.confirmed</c> with the registration's id and no other data, and
/// stores the registration again; the unit of work saves both, so a rolled-back confirmation records nothing (16 §3). A registration the
/// lifecycle no longer lets confirm is left as it is.
/// </summary>
internal sealed class ConfirmRegistrationHandler(IRegistrationRepository registrations, IBusinessEventRecorder events)
    : IRequestHandler<ConfirmRegistrationCommand, Result>
{
    public async ValueTask<Result> HandleAsync(ConfirmRegistrationCommand request, CancellationToken ct)
    {
        var registration = await registrations.FindAsync(request.Id, ct).ConfigureAwait(false);
        if (registration is null)
        {
            return Registration.Errors.NotFound;
        }

        if (!Registration.Lifecycle.PermittedTriggers(registration.Status).Contains(RegistrationTrigger.Confirm))
        {
            return Result.Success();
        }

        var confirmed = registration.Confirm();
        if (confirmed.IsFailure)
        {
            return confirmed;
        }

        events.Record(new BusinessEvent("registration.confirmed", registration.Id));
        await registrations.UpdateAsync(registration, ct).ConfigureAwait(false);
        return Result.Success();
    }
}
