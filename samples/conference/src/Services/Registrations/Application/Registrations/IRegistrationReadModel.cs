using YAF.Samples.Conference.Registrations.Application.Registrations.GetRegistration;
using YAF.Samples.Conference.Registrations.Domain.Registrations;

namespace YAF.Samples.Conference.Registrations.Application.Registrations;

/// <summary>
/// Reads registrations for the queries. The application owns this port; the service's infrastructure implements it with projections that
/// track nothing (05 §3). Query handlers use it instead of <see cref="IRegistrationRepository"/>.
/// </summary>
public interface IRegistrationReadModel
{
    /// <summary>Reads one registration.</summary>
    /// <param name="id">The registration's id.</param>
    /// <param name="ct">Cancels the operation.</param>
    /// <returns>The registration, or <see langword="null"/> when no registration with the id is visible to the caller.</returns>
    ValueTask<GetRegistrationResponse?> GetAsync(RegistrationId id, CancellationToken ct);
}
