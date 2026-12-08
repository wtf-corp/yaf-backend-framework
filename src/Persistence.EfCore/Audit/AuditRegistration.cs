using System.Diagnostics.Metrics;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using YAF.Application.Configuration;
using YAF.Application.Context;
using YAF.Application.Security;
using YAF.Application.Security.Protection;
using YAF.Infrastructure.Health;
using YAF.Persistence.EfCore.Migrator;

namespace YAF.Persistence.EfCore.Audit;

/// <summary>
/// Registers the services of the audit trail for a context (<c>05</c> §7). <c>AddYafDbContext</c> calls it once per context, so that the
/// audit trail's registrations stay in this file. A context that does not implement <see cref="IAuditDbContext"/> gets nothing (Q9). The
/// one context of the host that does gets <see cref="AuditOptions"/>, the scoped <see cref="IAuditSealer"/>, <see cref="IAuditCheckpoints"/> and
/// <see cref="IAuditChainVerifier"/> on that context with the <c>audit</c> ring required, the <see cref="TableAuditAnchor"/> as the default
/// <see cref="IAuditAnchor"/>, which an anchor the app registers replaces, the
/// <see cref="AuditSealerService"/>, a hosted singleton that takes no scoped service, the <see cref="UnsealedAuditMonitor"/> it measures into and the readiness check
/// <c>yaf.audit.&lt;context&gt;</c> on it. These services are the host's, not bound per context, so a second context that implements
/// <see cref="IAuditDbContext"/> is refused with an <see cref="InvalidOperationException"/> naming both (<c>05</c> §5).
/// </summary>
internal static class AuditRegistration
{
    private const string AuditSection = "Audit";

    public static IServiceCollection Add<TContext>(IServiceCollection services)
        where TContext : YafDbContext
    {
        if (typeof(IAuditDbContext).IsAssignableFrom(typeof(TContext)))
        {
            var first = services.Select(descriptor => descriptor.ImplementationInstance).OfType<AuditContext>().FirstOrDefault();
            if (first is not null)
            {
                throw new InvalidOperationException(
                    $"{typeof(TContext).FullName} implements {nameof(IAuditDbContext)}, and so does {first.Context.FullName}, registered "
                    + $"before it: the framework tables live in one context of the host. Keep the audit trail in {first.Context.Name}.");
            }

            services.AddSingleton(new AuditContext(typeof(TContext)));
            services.AddYafOptions<AuditOptions>(AuditSection);

            // The row source of YAF.Persistence.EfCore.PostgreSql reads through the same scope's context, in the transaction the sealer begins.
            services.AddScoped<IAuditSealer>(provider =>
                new AuditChainSealer(provider.GetRequiredService<TContext>(), provider.GetRequiredService<IAuditRowSource>()));

            // The checkpoints are signed under the audit ring, so the key ring's startup check requires a key of it (09 §6).
            services.AddYafKeyPurpose(KeyPurposes.Audit);
            services.AddScoped<IAuditCheckpoints>(provider => new AuditCheckpoints(
                provider.GetRequiredService<TContext>(),
                provider.GetRequiredService<IAuditSealer>(),
                provider.GetRequiredService<IKeyRing>(),
                provider.GetRequiredService<IExecutionContextAccessor>(),
                provider.GetRequiredService<TimeProvider>()));
            services.AddScoped<IAuditChainVerifier>(provider => new AuditChainVerifier(
                provider.GetRequiredService<TContext>(),
                provider.GetRequiredService<IKeyRing>(),
                provider.GetRequiredService<ISecurityEventRecorder>(),
                provider.GetRequiredService<IMeterFactory>(),
                provider.GetRequiredService<IAuditAnchor>() is TableAuditAnchor ? TableAnchor<TContext>(provider) : provider.GetRequiredService<IAuditAnchor>()));

            // An anchor registered before or after this one wins; the table anchor writes to the table of the context it verified.
            services.TryAddScoped<IAuditAnchor>(TableAnchor<TContext>);
            if (!services.Any(descriptor => descriptor.ServiceType == typeof(AuditSealerService)))
            {
                // One sealer loop per host. The descriptors are read once the container is built, when every hosted service is registered.
                services.AddSingleton(provider =>
                    ActivatorUtilities.CreateInstance<AuditSealerService>(provider, services.Any(IsMigratorWorker), typeof(TContext)));
                services.AddHostedService(provider => provider.GetRequiredService<AuditSealerService>());
                services.AddSingleton<UnsealedAuditMonitor>();
                services.AddHealthChecks().AddCheck<AuditHealthCheck>(
                    $"yaf.audit.{typeof(TContext).Name}", failureStatus: null, tags: [YafHealthTags.Ready], timeout: TimeSpan.FromSeconds(2));
            }
        }

        return services;
    }

    private static TableAuditAnchor TableAnchor<TContext>(IServiceProvider provider)
        where TContext : YafDbContext
        => new(provider.GetRequiredService<TContext>(), provider.GetRequiredService<TimeProvider>(), provider.GetRequiredService<ILogger<TableAuditAnchor>>());

    private static bool IsMigratorWorker(ServiceDescriptor descriptor) =>
        descriptor.ServiceType == typeof(IHostedService)
        && descriptor is { IsKeyedService: false, ImplementationType: { IsGenericType: true } type }
        && type.GetGenericTypeDefinition() == typeof(MigratorWorker<>);

    /// <summary>
    /// The interceptors of the audit trail for a context, appended by <c>AddYafDbContext</c> after its stamping, tenant and versioning
    /// interceptors: the <see cref="AuditInterceptor"/> for a context that implements <see cref="IAuditDbContext"/>, none for another.
    /// </summary>
    public static IEnumerable<IInterceptor> Interceptors<TContext>(IYafDbContextServices services)
        where TContext : YafDbContext
        => typeof(IAuditDbContext).IsAssignableFrom(typeof(TContext)) ? [new AuditInterceptor(services)] : [];

    // Records the one context of the host that implements IAuditDbContext.
    private sealed record AuditContext(Type Context);
}
