using YAF.Core.Ids;

namespace YAF.Samples.Conference.Registrations.Domain.Registrations;

/// <summary>The id of a <see cref="Registration"/>, assigned by the domain when the registration is submitted.</summary>
[TypedId]
public readonly partial record struct RegistrationId;
