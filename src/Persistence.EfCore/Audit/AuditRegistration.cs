using System.Diagnostics.Metrics;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using YAF.Application.Authorization;
using YAF.Application.Configuration;
using YAF.Application.Context;
using YAF.Application.Registration;
using YAF.Application.Security;
using YAF.Application.Security.Protection;
using YAF.Infrastructure.Health;
using YAF.Persistence.EfCore.Migrator;
using YAF.Persistence.EfCore.Workers;

namespace YAF.Persistence.EfCore.Audit;

/// <summary>
/// Registers the services of the audit trail for a context (<c>05</c> §7). <c>AddYafDbContext</c> calls it once per context, so that the
/// audit trail's registrations stay in this file. A context that does not implement <see cref="IAuditDbContext"/> gets nothing (Q9). The
/// one context of the host that does gets <see cref="AuditOptions"/>, the scoped <see cref="IAuditSealer"/>, <see cref="IAuditCheckpoints"/> and
/// <see cref="IAuditChainVerifier"/> on that context with the <c>audit</c> ring required, the <see cref="TableAuditAnchor"/> as the default
/// <see cref="IAuditAnchor"/>, which an anchor the app registers replaces, the cron job <see cref="AuditChainVerificationJob"/>, which a host
/// without <c>AddYafJobs</c> does not run, the
/// <see cref="AuditSealerService"/>, a hosted singleton that takes no scoped service, the <see cref="UnsealedAuditMonitor"/> it measures into and the readiness check
/// <c>yaf.audit.&lt;context&gt;</c> on it. It registers the lease lock (<c>AddYafLeaseLock</c>) for a context that implements
/// <see cref="ILeasesDbContext"/>, and the <see cref="AuditSealerLockCheck"/>, which fails the start of a host with no lock. These services are the host's, not bound per context, so a context that implements
/// <see cref="IAuditDbContext"/> after another context was registered is refused with an <see cref="InvalidOperationException"/> naming
/// both: the first context registered, the unit-of-work context, holds the framework tables (<c>05</c> §5).
/// </summary>
internal static class AuditRegistration
{
    private const string AuditSection = "Audit";

    public static IServiceCollection Add<TContext>(IServiceCollection services, Type? unitOfWorkContext)
        where TContext : YafDbContext
    {
        if (typeof(IAuditDbContext).IsAssignableFrom(typeof(TContext)))
        {
            if (unitOfWorkContext is not null)
            {
                throw YafDbContextServiceCollectionExtensions.NotTheUnitOfWorkContext(
                    typeof(TContext), $"implements {nameof(IAuditDbContext)}", unitOfWorkContext);
            }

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

            // The public seam for a package's cron job (plan 0032, T30). The job comes from a factory, so that a host without the elevation service
            // of AddYafApplication still passes validation on build.
            services.AddScoped(provider => new AuditChainVerificationJob(
                provider.GetRequiredService<IAuditChainVerifier>(), provider.GetRequiredService<ITenantElevation>()));
            services.AddSingleton(CronJobRegistration.Create<AuditChainVerificationJob>(
                AuditChainVerificationJob.CronJobName, AuditChainVerificationJob.DefaultSchedule));

            // One sealer loop per host: an audited context is refused after another context, and AddYafDbContext returns early for one already
            // registered. The descriptors are read once the container is built, when every hosted service is registered.
            services.AddSingleton(provider =>
                ActivatorUtilities.CreateInstance<AuditSealerService>(provider, services.Any(IsMigratorWorker), typeof(TContext)));
            services.AddHostedService(provider => provider.GetRequiredService<AuditSealerService>());
            services.AddSingleton<UnsealedAuditMonitor>();

            // The sealer's lock (07 §4): the lease lock of a context with the table of leases, which the advisory lock of AddYafPostgres and a lock
            // of the app replace; a host with none fails its start.
            if (typeof(ILeasesDbContext).IsAssignableFrom(typeof(TContext)))
            {
                services.AddYafLeaseLock<TContext>();
            }

            services.AddSingleton<IStartupCheck>(provider => new AuditSealerLockCheck(
                provider.GetRequiredService<IServiceProviderIsService>(), typeof(TContext), services.Any(IsMigratorWorker)));
            services.AddHealthChecks().AddCheck<AuditHealthCheck>(
                $"yaf.audit.{typeof(TContext).Name}", failureStatus: null, tags: [YafHealthTags.Ready], timeout: TimeSpan.FromSeconds(2));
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
}
