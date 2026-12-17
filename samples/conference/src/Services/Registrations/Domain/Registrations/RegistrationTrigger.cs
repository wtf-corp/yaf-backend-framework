namespace YAF.Samples.Conference.Registrations.Domain.Registrations;

/// <summary>What moves a <see cref="Registration"/> from one <see cref="RegistrationStatus"/> to another in <see cref="Registration.Lifecycle"/>.</summary>
public enum RegistrationTrigger
{
    /// <summary>A seat was reserved.</summary>
    Confirm,

    /// <summary>No seat could be reserved.</summary>
    Reject,

    /// <summary>The registration is called off.</summary>
    Cancel,
}
