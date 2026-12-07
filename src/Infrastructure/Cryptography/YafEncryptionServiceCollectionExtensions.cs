using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using YAF.Application.Configuration;
using YAF.Application.Security.Protection;

namespace YAF.Infrastructure.Cryptography;

/// <summary>Registers the key rings' settings and their key provider (<c>10</c> §1 rule 7, §2 row <c>Encryption</c>; <c>05</c> §6, Keys).</summary>
public static class YafEncryptionServiceCollectionExtensions
{
    private const string Section = "Encryption";

    /// <summary>
    /// Registers <see cref="EncryptionOptions"/> through <see cref="YafOptionsServiceCollectionExtensions.AddYafOptions"/>, bound from the
    /// section <c>Encryption</c>; the key provider <c>configuration</c> as a keyed <see cref="IKeyProvider"/>, which reads the rings from
    /// <c>Encryption:Keys:&lt;purpose&gt;:&lt;id&gt;</c> and <c>Encryption:Current:&lt;purpose&gt;</c>; and an <see cref="IKeyProvider"/>
    /// that is the keyed provider named by <c>Encryption:KeyProvider</c>. An <see cref="IKeyProvider"/> the host registered first is kept.
    /// Calling it again registers nothing twice.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A host does not start, and the failure names the key, when a key of <c>Encryption:Keys</c> is not base64, when a key id is not
    /// <c>[a-z0-9-]{1,32}</c>, or when <c>Encryption:KeyProvider</c> names a key under which no package registered an
    /// <see cref="IKeyProvider"/>: reference that provider's package and call its <c>Add</c> method.
    /// </para>
    /// <para><c>AddYafInfrastructure</c> calls it.</para>
    /// </remarks>
    /// <param name="services">The application's services.</param>
    /// <returns><paramref name="services"/>.</returns>
    /// <example>
    /// <code language="csharp">
    /// builder.Services.AddYafEncryption();
    /// // appsettings: "Encryption": { "Current": { "encryption": "2026-12" } },
    /// // and Encryption:Keys:encryption:2026-12 (base64 of 32 random bytes) from the secret store
    /// </code>
    /// </example>
    public static IServiceCollection AddYafEncryption(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddYafOptions<EncryptionOptions>(Section);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<EncryptionOptions>, EncryptionOptionsValidation>());
        services.TryAddKeyedSingleton<IKeyProvider, ConfigurationKeyProvider>(ConfigurationKeyProvider.Key);
        services.TryAddSingleton<IKeyProvider>(provider =>
            provider.GetRequiredKeyedService<IKeyProvider>(provider.GetRequiredService<IOptions<EncryptionOptions>>().Value.KeyProvider));
        return services;
    }
}
