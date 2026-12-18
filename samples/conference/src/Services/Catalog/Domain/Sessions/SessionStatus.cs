namespace YAF.Samples.Conference.Catalog.Domain.Sessions;

/// <summary>Where a <see cref="Session"/> is in its lifecycle. The values carry no data, so this is a plain enum.</summary>
public enum SessionStatus
{
    /// <summary>Created by the organiser and not yet published.</summary>
    Draft,

    /// <summary>Published by the organiser; it is on the programme.</summary>
    Published,

    /// <summary>Cancelled by the organiser after it was published; it takes no more registrations.</summary>
    Cancelled,

    /// <summary>Closed by the service after its schedule ended; it takes no more registrations.</summary>
    Closed,
}
