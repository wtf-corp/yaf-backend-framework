namespace YAF.Samples.Conference.Catalog.Domain.Sessions;

/// <summary>Where a <see cref="Session"/> is in its lifecycle. The values carry no data, so this is a plain enum.</summary>
public enum SessionStatus
{
    /// <summary>Created by the organiser and not yet published.</summary>
    Draft,
}
