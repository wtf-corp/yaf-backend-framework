using YAF.Samples.Conference.Registrations.Domain.Registrations;

namespace YAF.Samples.Conference.Registrations.Application.Registrations.SubmitRegistration;

/// <summary>The outcome of <see cref="SubmitRegistrationCommand"/>.</summary>
/// <param name="Id">The id of the new registration.</param>
public sealed record SubmitRegistrationResponse(RegistrationId Id);
