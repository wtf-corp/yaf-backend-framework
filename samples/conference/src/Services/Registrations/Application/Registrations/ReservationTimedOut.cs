namespace YAF.Samples.Conference.Registrations.Application.Registrations;

#region timeout
/// <summary>
/// The timeout <see cref="RegistrationProcess"/> requests when it asks for a seat. It carries nothing: the job names its process, whose state
/// holds the ids.
/// </summary>
internal sealed record ReservationTimedOut;
#endregion
