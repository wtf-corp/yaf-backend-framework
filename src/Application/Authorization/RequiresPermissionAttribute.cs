namespace YAF.Application.Authorization;

/// <summary>
/// Declares that a request may be sent only by a caller who holds <paramref name="permission"/> of <paramref name="feature"/> in the
/// request's tenant. It is one of the four authorization markers, and a request type carries exactly one of them.
/// </summary>
/// <remarks>
/// The authorization middleware reads the marker, and the HTTP endpoint helpers derive the edge check from it, so it is not repeated on
/// the endpoint. The pair must be declared in a capability catalogue. The marker is not inherited: a derived request declares its own.
/// </remarks>
/// <example>
/// <code language="csharp">
/// [RequiresPermission("sessions", "manage")]
/// public sealed record CreateSessionCommand(string Title) : ICommand&lt;Result&lt;SessionId&gt;&gt;;
/// </code>
/// </example>
/// <param name="feature">The name of the feature that declares the permission.</param>
/// <param name="permission">The name of the permission within the feature.</param>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class RequiresPermissionAttribute(string feature, string permission) : Attribute
{
    /// <summary>Gets the name of the feature that declares the permission.</summary>
    public string Feature { get; } = feature;

    /// <summary>Gets the name of the permission within the feature.</summary>
    public string Permission { get; } = permission;
}
