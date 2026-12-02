namespace YAF.Application.Authorization;

/// <summary>
/// Lists the features of the registered capability catalogues, with the built-in feature <c>yaf</c> and its privileged permission
/// <c>cross-tenant</c>, and finds a permission by its pair. <c>AddYafApplication</c> registers it; the catalogues are checked when they are
/// registered, so every listed name is valid and unique.
/// </summary>
public interface ICapabilityProvider
{
    /// <summary>Gets the features: <c>yaf</c> first, then those of the catalogues in the order they were registered.</summary>
    IReadOnlyList<Feature> Features { get; }

    /// <summary>Finds the permission named <paramref name="permission"/> of the feature named <paramref name="feature"/>.</summary>
    /// <param name="feature">The name of the feature.</param>
    /// <param name="permission">The name of the permission within the feature.</param>
    /// <returns>The permission, or <see langword="null"/> when no registered feature declares the pair.</returns>
    Permission? Find(string feature, string permission);
}
