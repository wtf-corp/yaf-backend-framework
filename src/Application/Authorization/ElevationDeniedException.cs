namespace YAF.Application.Authorization;

/// <summary>
/// Thrown by <see cref="ITenantElevation.CrossTenantAsync"/> when the actor is neither a system principal nor holds the permission
/// <c>yaf.cross-tenant</c> in the current tenant. The exception boundary of the pipeline turns it into <see cref="AuthorizationErrors.Forbidden"/>.
/// </summary>
public sealed class ElevationDeniedException : Exception
{
    /// <summary>Creates the exception with a default message.</summary>
    public ElevationDeniedException()
        : base("The actor may not open a cross-tenant elevation.")
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    /// <param name="message">The message.</param>
    public ElevationDeniedException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with a message and the exception that caused it.</summary>
    /// <param name="message">The message.</param>
    /// <param name="innerException">The exception that caused it.</param>
    public ElevationDeniedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
