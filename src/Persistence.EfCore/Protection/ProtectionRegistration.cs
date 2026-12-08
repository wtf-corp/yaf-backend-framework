using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using YAF.Application.Configuration;
using YAF.Application.Security.Protection;
using YAF.Infrastructure.Health;

namespace YAF.Persistence.EfCore.Protection;

/// <summary>
/// Registers the services of field protection for a context (<c>05</c> §6). <c>AddYafDbContext</c> calls it once per context, so that
/// protection's registrations stay in this file: the subject key store of a context that implements <see cref="ISubjectKeysDbContext"/>,
/// scoped as the key ring it wraps keys with, which is also its <see cref="ISubjectKeys"/>, and the instance's cache of unwrapped keys, a
/// singleton that takes no scoped service; the field protector, scoped as the key ring, for a context whose model has a protected field or
/// that implements <see cref="ISubjectKeysDbContext"/>, which then requires the <c>encryption</c> and <c>lookup</c> rings; and for such a
/// context its <see cref="IReEncryption"/>, a singleton that takes no scoped service, and the readiness check of its re-encryption, degraded
/// while values are left (<c>12</c> §6). A context that reaches a protected data class marked <see cref="SharedAcrossTenantsAttribute"/> gets
/// the startup check <see cref="ProtectedDataStartupCheck"/>, which refuses it. The protector and the subject keys are the host's, not bound
/// per context, so a second context with protected data or subject keys is refused with an <see cref="InvalidOperationException"/> naming
/// both (<c>05</c> §5).
/// </summary>
internal static class ProtectionRegistration
{
    private const BindingFlags AllInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    public static IServiceCollection Add<TContext>(IServiceCollection services)
        where TContext : YafDbContext
    {
        var keepsSubjectKeys = typeof(ISubjectKeysDbContext).IsAssignableFrom(typeof(TContext));
        var protectedClasses = ProtectedDataClasses(typeof(TContext));
        if (keepsSubjectKeys || protectedClasses.Count > 0)
        {
            var first = services.Select(descriptor => descriptor.ImplementationInstance).OfType<ProtectedContext>().FirstOrDefault();
            if (first is not null)
            {
                throw new InvalidOperationException(
                    $"{typeof(TContext).FullName} holds protected data or implements {nameof(ISubjectKeysDbContext)}, and so does "
                    + $"{first.Context.FullName}, registered before it: a host's field protector and subject keys belong to one context. "
                    + $"Keep the protected data and the subject keys in {first.Context.Name}.");
            }

            services.AddSingleton(new ProtectedContext(typeof(TContext)));
        }

        if (keepsSubjectKeys)
        {
            services.TryAddScoped<SubjectKeyStore<TContext>>();
            services.TryAddSingleton<SubjectKeyCache<TContext>>();
            services.TryAddScoped<ISubjectKeys>(provider => provider.GetRequiredService<SubjectKeyStore<TContext>>());
        }

        var shared = protectedClasses.Where(type => type.IsDefined(typeof(SharedAcrossTenantsAttribute), inherit: false)).ToList();
        if (shared.Count > 0)
        {
            services.AddSingleton<IStartupCheck>(new ProtectedDataStartupCheck(shared));
        }

        if (keepsSubjectKeys || protectedClasses.Count > 0)
        {
            services.AddYafKeyPurpose(KeyPurposes.Encryption);
            services.AddYafKeyPurpose(KeyPurposes.Lookup);
            services.TryAddScoped<IFieldProtector, FieldProtector<TContext>>();
            services.TryAddSingleton<ReEncryption<TContext>>();
            services.TryAddSingleton<IReEncryption>(provider => provider.GetRequiredService<ReEncryption<TContext>>());
            services.AddHealthChecks().Add(new HealthCheckRegistration(
                $"yaf.reencryption.{typeof(TContext).Name}",
                provider => new ReEncryptionHealthCheck(provider.GetRequiredService<ReEncryption<TContext>>().LastRemaining),
                HealthStatus.Degraded,
                [YafHealthTags.Ready],
                TimeSpan.FromSeconds(2)));
        }

        return services;
    }

    // The data classes with protected fields that the context's sets reach, through the sets' types and their child collections and
    // references. The model is not built when services are registered, so its entity types are found from the context's DbSet properties,
    // public or not. A data class the context configures only in OnModelCreating, with no set that reaches it, is not found: the context then has
    // no IFieldProtector, and the repository base, which requires one for a protected data class, throws instead of saving clear text.
    private static List<Type> ProtectedDataClasses(Type context)
    {
        var pending = new Stack<Type>(context.GetProperties(AllInstance)
            .Where(property => property.PropertyType.IsGenericType && property.PropertyType.GetGenericTypeDefinition() == typeof(DbSet<>))
            .Select(property => property.PropertyType.GetGenericArguments()[0]));
        var seen = new HashSet<Type>();
        var found = new List<Type>();
        while (pending.TryPop(out var type))
        {
            if (!seen.Add(type))
            {
                continue;
            }

            if (typeof(IProtectedData).IsAssignableFrom(type))
            {
                found.Add(type);
            }

            foreach (var property in type.GetProperties(AllInstance))
            {
                var reached = property.PropertyType.IsGenericType ? property.PropertyType.GetGenericArguments()[0] : property.PropertyType;
                if (typeof(AggregateData).IsAssignableFrom(reached) || typeof(OwnedEntityData).IsAssignableFrom(reached))
                {
                    pending.Push(reached);
                }
            }
        }

        return found;
    }

    // Records the one context of the host with protected data or subject keys.
    private sealed record ProtectedContext(Type Context);
}
