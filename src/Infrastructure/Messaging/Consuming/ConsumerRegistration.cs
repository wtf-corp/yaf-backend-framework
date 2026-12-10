using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace YAF.Infrastructure.Messaging.Consuming;

// The consumer runtime (T21–T23) registers its services here; MessagingRegistration calls it once per host, so that the lanes of plan 0027
// do not meet in one registration file.
internal static class ConsumerRegistration
{
    internal static void Add(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<MessageDispatcher>();

        // The descriptors are read when the container is built, so a migrator worker added after AddYafMessaging is seen.
        services.AddHostedService(provider =>
            new MessageConsumer(provider, provider.GetRequiredService<IntegrationEventRegistry>(), MigratorHost.IsMigrator(services)));
    }
}
