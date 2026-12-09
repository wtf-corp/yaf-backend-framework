using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace YAF.Infrastructure.Messaging;

// Whether a host is a migrator: it registers MigratorWorker<TDbContext> of YAF.Persistence.EfCore, which references this package and so
// cannot be named here. Read in a factory, when the container is built, so that a worker added after AddYafMessaging is seen.
internal static class MigratorHost
{
    private const string MigratorWorker = "YAF.Persistence.EfCore.Migrator.MigratorWorker`1";

    internal static bool IsMigrator(IServiceCollection services) => services.Any(IsMigratorWorker);

    private static bool IsMigratorWorker(ServiceDescriptor descriptor) =>
        descriptor.ServiceType == typeof(IHostedService)
        && descriptor is { IsKeyedService: false, ImplementationType: { IsGenericType: true } type }
        && type.GetGenericTypeDefinition().FullName == MigratorWorker;
}
