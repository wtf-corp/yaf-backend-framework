using Microsoft.Extensions.DependencyInjection;

namespace YAF.Application.Security.Protection;

/// <summary>
/// Records which purposes of the key ring the registered components need, so that the key ring's startup check requires a usable key for
/// those rings and no other (<c>05</c> §6, Keys). A package declares its purposes here without a reference to <c>YAF.Infrastructure</c>.
/// </summary>
public static class KeyPurposeServiceCollectionExtensions
{
    /// <summary>Records that a registered component needs the ring of <paramref name="purpose"/>. Calling it again for the same purpose
    /// records nothing twice.</summary>
    /// <param name="services">The application's services.</param>
    /// <param name="purpose">One of <see cref="KeyPurposes.All"/>.</param>
    /// <returns><paramref name="services"/>, for chaining.</returns>
    /// <exception cref="ArgumentException"><paramref name="purpose"/> is not one of <see cref="KeyPurposes.All"/>. The message names it.</exception>
    /// <example>
    /// <code>
    /// services.AddYafKeyPurpose(KeyPurposes.Encryption).AddYafKeyPurpose(KeyPurposes.Lookup);
    /// </code>
    /// </example>
    public static IServiceCollection AddYafKeyPurpose(this IServiceCollection services, string purpose)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(purpose);
        if (!KeyPurposes.All.Contains(purpose, StringComparer.Ordinal))
        {
            throw new ArgumentException($"'{purpose}' is not a key purpose; use one of KeyPurposes.All.", nameof(purpose));
        }

        if (!services.Any(descriptor => descriptor.ImplementationInstance is RequiredKeyPurpose registered && registered.Purpose == purpose))
        {
            services.AddSingleton(new RequiredKeyPurpose(purpose));
        }

        return services;
    }

    /// <summary>Gets the purposes recorded with <see cref="AddYafKeyPurpose"/>: the rings that must have a usable key at startup.</summary>
    /// <param name="services">The built service provider.</param>
    /// <returns>Each recorded purpose once, in the order of registration; empty when no component needs a ring.</returns>
    public static IReadOnlyList<string> GetYafKeyPurposes(this IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return [.. services.GetServices<RequiredKeyPurpose>().Select(required => required.Purpose)];
    }

    private sealed record RequiredKeyPurpose(string Purpose);
}
