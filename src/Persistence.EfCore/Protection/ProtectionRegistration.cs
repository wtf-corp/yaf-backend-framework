using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace YAF.Persistence.EfCore.Protection;

/// <summary>
/// Registers the services of field protection for a context (<c>05</c> §6). <c>AddYafDbContext</c> calls it once per context, so that
/// protection's registrations stay in this file: the subject key store of a context that implements <see cref="ISubjectKeysDbContext"/>,
/// scoped as the key ring it wraps keys with, which is also its <see cref="ISubjectKeys"/>, and the instance's cache of unwrapped keys, a
/// singleton that takes no scoped service; the field protector and re-encryption are added here.
/// </summary>
internal static class ProtectionRegistration
{
    public static IServiceCollection Add<TContext>(IServiceCollection services)
        where TContext : YafDbContext
    {
        if (typeof(ISubjectKeysDbContext).IsAssignableFrom(typeof(TContext)))
        {
            services.TryAddScoped<SubjectKeyStore<TContext>>();
            services.TryAddSingleton<SubjectKeyCache<TContext>>();
            services.TryAddScoped<ISubjectKeys>(provider => provider.GetRequiredService<SubjectKeyStore<TContext>>());
        }

        return services;
    }
}
