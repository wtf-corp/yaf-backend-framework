namespace YAF.Samples.Conference.Registrations.Domain.Registrations;

/// <summary>Where a <see cref="Registration"/> is in its lifecycle, <see cref="Registration.Lifecycle"/>. The values carry no data, so this is a plain enum.</summary>
public enum RegistrationStatus
{
    /// <summary>Submitted; the seat is not yet reserved.</summary>
    Pending,

    /// <summary>A seat is reserved for the attendee.</summary>
    Confirmed,

    /// <summary>No seat could be reserved; the reason says why.</summary>
    Rejected,

    /// <summary>Cancelled before or after it was confirmed; the reason says why.</summary>
    Cancelled,
}
