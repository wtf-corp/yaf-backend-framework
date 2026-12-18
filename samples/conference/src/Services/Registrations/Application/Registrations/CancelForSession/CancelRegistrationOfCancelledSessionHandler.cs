using YAF.Application;
using YAF.Application.Jobs;
using YAF.Core.Results;
using YAF.Samples.Conference.Registrations.Application.Registrations.Settle;
using YAF.Samples.Conference.Registrations.Domain.Registrations;

namespace YAF.Samples.Conference.Registrations.Application.Registrations.CancelForSession;

/// <summary>
/// Cancels the registration with the reason <see cref="Reason"/>, through the <c>[SystemOnly]</c> <see cref="CancelRegistrationCommand"/>. A
/// job that runs twice finds the registration cancelled already, and the command succeeds.
/// </summary>
internal sealed class CancelRegistrationOfCancelledSessionHandler(IDispatcher dispatcher) : IJobHandler<CancelRegistrationOfCancelledSession>
{
    /// <summary>The code of why the registration is cancelled: its session was.</summary>
    internal const string Reason = "registrations.registration.session_cancelled";

    public async ValueTask<Result> HandleAsync(CancelRegistrationOfCancelledSession job, JobContext context, CancellationToken ct) =>
        await dispatcher.SendAsync(new CancelRegistrationCommand(RegistrationId.From(job.RegistrationId), Reason), ct).ConfigureAwait(false);
}
