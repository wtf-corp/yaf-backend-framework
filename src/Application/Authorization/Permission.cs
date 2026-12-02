namespace YAF.Application.Authorization;

/// <summary>
/// A permission of a <see cref="Authorization.Feature"/>, declared with <see cref="Define"/> and passed to
/// <see cref="Authorization.Feature.Define"/>. A privileged permission is always checked against the privilege source, never a cache,
/// and its use is always a security event.
/// </summary>
public sealed class Permission
{
    private Permission(string name, bool privileged)
    {
        Name = name;
        Privileged = privileged;
    }

    /// <summary>Gets the name of the permission within its feature: lower-case letters, digits, <c>-</c> and <c>.</c>.</summary>
    public string Name { get; }

    /// <summary>Gets a value indicating whether the permission is privileged.</summary>
    public bool Privileged { get; }

    /// <summary>Gets the name of the feature that declares the permission, or <see langword="null"/> before a feature takes it.</summary>
    public string? Feature { get; private set; }

    /// <summary>Declares a permission. Its name is checked when the catalogue that holds it is registered.</summary>
    /// <param name="name">The name of the permission within its feature.</param>
    /// <param name="privileged">Whether the permission is privileged.</param>
    /// <returns>The permission, which belongs to no feature yet.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    public static Permission Define(string name, bool privileged = false)
    {
        ArgumentNullException.ThrowIfNull(name);
        return new Permission(name, privileged);
    }

    /// <summary>Makes the permission belong to the feature named <paramref name="feature"/>.</summary>
    /// <param name="feature">The name of the feature that takes the permission.</param>
    /// <exception cref="ArgumentException">The permission already belongs to a feature.</exception>
    internal void AssignTo(string feature)
    {
        if (Feature is not null)
        {
            throw new ArgumentException($"Permission '{Name}' already belongs to feature '{Feature}'.", nameof(feature));
        }

        Feature = feature;
    }
}
