namespace YAF.Application.Authorization;

/// <summary>
/// A feature of a service and the permissions it declares, held in a public static field of an <see cref="ICapabilityCatalog"/>.
/// </summary>
public sealed class Feature
{
    private Feature(string name, IReadOnlyList<Permission> permissions)
    {
        Name = name;
        All = permissions;
    }

    /// <summary>Gets the name of the feature: lower-case letters, digits and <c>-</c>.</summary>
    public string Name { get; }

    /// <summary>Gets the permissions of the feature, in the order they were declared.</summary>
    public IReadOnlyList<Permission> All { get; }

    /// <summary>Gets the permission of the feature named <paramref name="permission"/>.</summary>
    /// <param name="permission">The name of the permission.</param>
    /// <returns>The permission.</returns>
    /// <exception cref="KeyNotFoundException">The feature declares no permission of that name.</exception>
    public Permission this[string permission] =>
        All.FirstOrDefault(candidate => string.Equals(candidate.Name, permission, StringComparison.Ordinal))
        ?? throw new KeyNotFoundException($"Feature '{Name}' declares no permission '{permission}'.");

    /// <summary>
    /// Declares a feature with its permissions, which then belong to it. The names are checked when the catalogue that holds the feature
    /// is registered.
    /// </summary>
    /// <param name="name">The name of the feature.</param>
    /// <param name="permissions">The permissions of the feature, each created by <see cref="Permission.Define"/> for this feature only.</param>
    /// <returns>The feature.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/>, <paramref name="permissions"/> or one of them is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">A permission already belongs to another feature.</exception>
    public static Feature Define(string name, params Permission[] permissions)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(permissions);
        foreach (var permission in permissions)
        {
            ArgumentNullException.ThrowIfNull(permission, nameof(permissions));
            permission.AssignTo(name);
        }

        return new Feature(name, [.. permissions]);
    }
}
