using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using YAF.Application;
using YAF.Application.Configuration;
using YAF.Application.Security.Protection;

namespace YAF.Infrastructure.Cryptography;

/// <summary>Registers the key rings' settings and their key provider (<c>10</c> §1 rule 7, §2 row <c>Encryption</c>; <c>05</c> §6, Keys).</summary>
public static class YafEncryptionServiceCollectionExtensions
{
    private const string Section = "Encryption";
    private const string MigratorWorker = "YAF.Persistence.EfCore.Migrator.MigratorWorker`1";

    /// <summary>
    /// Registers <see cref="EncryptionOptions"/> through <see cref="YafOptionsServiceCollectionExtensions.AddYafOptions"/>, bound from the
    /// section <c>Encryption</c>; the key provider <c>configuration</c> as a keyed <see cref="IKeyProvider"/>, which reads the rings from
    /// <c>Encryption:Keys:&lt;purpose&gt;:&lt;id&gt;</c> and <c>Encryption:Current:&lt;purpose&gt;</c>; and an <see cref="IKeyProvider"/>
    /// that is the keyed provider named by <c>Encryption:KeyProvider</c>. An <see cref="IKeyProvider"/> the host registered first is kept.
    /// It also registers the <c>yaf1</c> <see cref="ICryptoSuite"/> and the scoped <see cref="IKeyRing"/> that protects, unprotects and hashes
    /// with the rings of that provider; the key ring records <c>crypto.key_missing</c> and <c>crypto.decrypt_failed</c> through the
    /// <see cref="YAF.Application.Security.ISecurityEventRecorder"/> and counts <c>yaf.crypto.operations</c> by purpose; and the scoped
    /// <see cref="ILookupHasher"/> that hashes searchable values under the <c>lookup</c> ring. Calling it again registers nothing twice.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A host does not start, and the failure names the key, when a key of <c>Encryption:Keys</c> is not base64, when a key id is not
    /// <c>[a-z0-9-]{1,32}</c>, or when <c>Encryption:KeyProvider</c> names a key under which no package registered an
    /// <see cref="IKeyProvider"/>: reference that provider's package and call its <c>Add</c> method.
    /// </para>
    /// <para>
    /// Each ring a registered component needs (<see cref="KeyPurposeServiceCollectionExtensions.AddYafKeyPurpose"/>) must have a current key of
    /// 256 bits, and no two of those rings may hold the same key material; otherwise the host does not start, and the failure names
    /// <c>Encryption:Current:&lt;purpose&gt;</c> or the key. In Development a ring without a current key gets a random key for the process
    /// when <c>Encryption:AllowEphemeralKey</c> is <see langword="true"/>, with a startup warning (event <c>EphemeralKeyGenerated</c>);
    /// <c>Encryption:AllowEphemeralKey</c> is an unsafe option, refused outside Development unless <c>Security:AcknowledgedUnsafe</c> lists
    /// it, and even then no ring gets a random key there. A host that runs the migrator worker requires no ring, since it never encrypts.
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
        services.TryAddSingleton<ICryptoSuite, Yaf1CryptoSuite>();
        services.TryAddSingleton<KeyRing.Rings>();
        services.TryAddScoped<IKeyRing, KeyRing>();
        services.TryAddScoped<ILookupHasher, LookupHasher>();
        services.AddYafUnsafeOption(
            $"{Section}:{nameof(EncryptionOptions.AllowEphemeralKey)}",
            "Gives a ring that has no current key a random key for the process in Development, so values it protects cannot be read by another "
            + "process; outside Development a ring without a usable key still fails the start.");
        if (!services.Any(descriptor => descriptor.ServiceType == typeof(KeyRingStartupCheck)))
        {
            // The descriptors are read once the container is built, when every hosted service is registered.
            services.AddSingleton(provider => new KeyRingStartupCheck(provider, services.Any(IsMigratorWorker)));
            services.AddSingleton<IStartupCheck>(provider => provider.GetRequiredService<KeyRingStartupCheck>());
        }

        return services;
    }

    // MigratorWorker<TDbContext> of YAF.Persistence.EfCore, which references this package and so cannot be named here.
    private static bool IsMigratorWorker(ServiceDescriptor descriptor) =>
        descriptor.ServiceType == typeof(IHostedService)
        && descriptor is { IsKeyedService: false, ImplementationType: { IsGenericType: true } type }
        && type.GetGenericTypeDefinition().FullName == MigratorWorker;
}
