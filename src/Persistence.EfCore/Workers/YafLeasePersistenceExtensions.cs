using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using YAF.Application;
using YAF.Application.Configuration;
using YAF.Infrastructure.Workers;
using YAF.Persistence.EfCore.Migrator;

namespace YAF.Persistence.EfCore.Workers;

/// <summary>Names the context that holds the leases of a host's singleton workers (<c>07</c> §4).</summary>
public static class YafLeasePersistenceExtensions
{
    /// <summary>
    /// Registers the lock that keeps a lease row in <typeparamref name="TContext"/>, the table <c>yaf_leases</c>, as the host's
    /// <see cref="IDistributedLock"/>, unless one is registered. Calling it again registers nothing twice.
    /// </summary>
    /// <remarks>
    /// <para>A lease lasts 30 seconds and its holder renews it every 10. A holder that stops releases it at once; the lease of one that died
    /// can be taken by another instance once it has expired. A holder that cannot renew loses the lock at the expiry. The expiry is compared
    /// with each instance's own clock, so two holders can overlap briefly: the guarded work is idempotent.</para>
    /// <para>Each statement runs in a scope and a transaction of its own, never in the caller's unit of work. The host registers
    /// <typeparamref name="TContext"/> with <see cref="YafDbContextServiceCollectionExtensions.AddYafDbContext{TContext}"/> or
    /// <c>AddYafPostgres</c>; otherwise its start fails, naming the context, except in a migrator host. The host also calls
    /// <see cref="YafApplicationServiceCollectionExtensions.AddYafApplication"/>; otherwise taking a lock throws
    /// <see cref="InvalidOperationException"/>. The name of a lock has at most 200 characters: taking a longer one throws
    /// <see cref="ArgumentException"/>.</para>
    /// </remarks>
    /// <typeparam name="TContext">The service's context; it implements <see cref="ILeasesDbContext"/>.</typeparam>
    /// <param name="services">The application's services.</param>
    /// <returns><paramref name="services"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="services"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">
    /// <typeparamref name="TContext"/> does not implement <see cref="ILeasesDbContext"/>. The message names the context.
    /// </exception>
    /// <example>
    /// <code language="csharp">
    /// builder.AddYafPostgres&lt;CatalogDbContext&gt;("catalog");
    /// builder.Services.AddYafLeaseLock&lt;CatalogDbContext&gt;();
    /// builder.Services.AddYafSingletonWorker&lt;SeatSweeper&gt;();
    /// </code>
    /// </example>
    public static IServiceCollection AddYafLeaseLock<TContext>(this IServiceCollection services)
        where TContext : YafDbContext
    {
        ArgumentNullException.ThrowIfNull(services);
        if (!typeof(ILeasesDbContext).IsAssignableFrom(typeof(TContext)))
        {
            throw new InvalidOperationException(
                $"{nameof(AddYafLeaseLock)}<{typeof(TContext).Name}>: {typeof(TContext).FullName} does not implement "
                + $"{nameof(ILeasesDbContext)}, so its model has no table for leases. Implement {nameof(ILeasesDbContext)} on the context and "
                + "add a migration.");
        }

        if (services.Any(descriptor => descriptor.ServiceType == typeof(IDistributedLock) && !descriptor.IsKeyedService))
        {
            return services;
        }

        services.AddSingleton<IDistributedLock, LeaseDistributedLock<TContext>>();

        // The descriptors are read once the container is built, when a migrator worker added later is registered too.
        services.AddSingleton<IStartupCheck>(provider => new LeaseContextStartupCheck(
            provider.GetRequiredService<IServiceProviderIsService>(), typeof(TContext), services.Any(IsMigratorWorker)));
        return services;
    }

    private static bool IsMigratorWorker(ServiceDescriptor descriptor) =>
        descriptor.ServiceType == typeof(IHostedService)
        && descriptor is { IsKeyedService: false, ImplementationType: { IsGenericType: true } type }
        && type.GetGenericTypeDefinition() == typeof(MigratorWorker<>);
}

// Fails the start when the lock's context is not registered (10 §1, fail at startup), instead of the first TryAcquireAsync; a migrator takes
// no lock and is not checked.
file sealed class LeaseContextStartupCheck(IServiceProviderIsService services, Type context, bool migrator) : IStartupCheck
{
    public string Name => "lease-lock-context";

    public ValueTask<StartupCheckResult> RunAsync(CancellationToken ct) => ValueTask.FromResult(migrator || services.IsService(context)
        ? StartupCheckResult.Ok()
        : StartupCheckResult.Failed($"AddYafLeaseLock<{context.Name}> keeps the leases in {context.FullName}, and it is not registered: "
            + "register it with AddYafDbContext or its provider's method, such as AddYafPostgres."));
}
