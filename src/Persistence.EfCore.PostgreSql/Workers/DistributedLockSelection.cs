using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using YAF.Application.Telemetry;
using YAF.Infrastructure.Workers;
using YAF.Persistence.EfCore.Migrator;
using YAF.Persistence.EfCore.Workers;

namespace YAF.Persistence.EfCore.PostgreSql.Workers;

// Chooses the lock of the host's singleton workers (07 §4; 05 §10; ADR-0047; plan 0032, T54): the session advisory lock when
// ConnectionStrings:<name>-direct is set, otherwise the lease lock, which AddYafLeaseLock registers. It refuses nothing: the worker host fails
// the start of a host that has a singleton worker and no lock.
internal static partial class DistributedLockSelection
{
    // The advisory lock replaces the lease lock when that is registered already, and AddYafLeaseLock adds its own with TryAdd, so it wins in
    // either call order. A lock the app registered itself stays.
    internal static void Add(IServiceCollection services, IConfiguration configuration, string connectionName)
    {
        var directConnectionKey = $"ConnectionStrings:{connectionName}-direct";
        if (configuration.GetConnectionString($"{connectionName}-direct") is { Length: > 0 } direct
            && Registered(services) is var registered
            && (registered is null || IsLease(registered)))
        {
            services.Replace(ServiceDescriptor.Singleton<IDistributedLock>(new AdvisoryDistributedLock(direct, directConnectionKey)));
        }

        // One per host, also with several contexts. The descriptors are read when the host is built, so a later registration is seen. Only a
        // host that runs a singleton worker logs the mode: one with no worker has no lock, and a migrator runs no worker (SingletonWorkerHost).
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, ModeLog>(provider => new ModeLog(
            provider.GetRequiredService<ILogger<ModeLog>>(), Registered(services), directConnectionKey, RunsAWorker(services))));
    }

    private static bool RunsAWorker(IServiceCollection services)
        => services.Any(descriptor => descriptor.ServiceType == typeof(ISingletonWorker)) && !services.Any(IsMigratorWorker);

    private static bool IsMigratorWorker(ServiceDescriptor descriptor) =>
        descriptor.ServiceType == typeof(IHostedService)
        && descriptor is { IsKeyedService: false, ImplementationType: { IsGenericType: true } type }
        && type.GetGenericTypeDefinition() == typeof(MigratorWorker<>);

    // The registration that GetRequiredService<IDistributedLock>() resolves.
    private static ServiceDescriptor? Registered(IServiceCollection services)
        => services.LastOrDefault(descriptor => descriptor.ServiceType == typeof(IDistributedLock) && !descriptor.IsKeyedService);

    // The lease lock is internal to YAF.Persistence.EfCore, whose only lock it is.
    private static bool IsLease(ServiceDescriptor descriptor)
        => descriptor.ImplementationType?.Assembly == typeof(YafLeasePersistenceExtensions).Assembly;

    // Logs the mode once at start, in a host that runs a singleton worker. A lock of the app has none.
    internal sealed partial class ModeLog(ILogger<ModeLog> logger, ServiceDescriptor? registered, string directConnectionKey, bool runsAWorker)
        : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken)
        {
            if (!runsAWorker)
            {
                return Task.CompletedTask;
            }

            if (registered?.ImplementationInstance is AdvisoryDistributedLock advisory)
            {
                LockMode(logger, "a session advisory lock", advisory.ConnectionKey, "set");
            }
            else if (registered is null || IsLease(registered))
            {
                LockMode(logger, "a lease row", directConnectionKey, "not set");
            }

            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        [LoggerMessage(EventId = TelemetryCatalog.SingletonLockMode, EventName = nameof(TelemetryCatalog.SingletonLockMode), Level = LogLevel.Information,
            Message = "Singleton workers are locked by {LockMode}: {DirectConnectionKey} is {DirectConnectionState}")]
        private static partial void LockMode(ILogger logger, string lockMode, string directConnectionKey, string directConnectionState);
    }
}
