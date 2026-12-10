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

        // The descriptors are read when the container is built, so a migrator worker added after AddYafMessaging is seen. The fallback starts
        // before the consumer subscribes, so that its standing scope is open before the first message.
        services.TryAddSingleton(provider =>
            new DeadLetterFallback(provider, provider.GetRequiredService<IntegrationEventRegistry>(), MigratorHost.IsMigrator(services)));
        services.AddHostedService(provider => provider.GetRequiredService<DeadLetterFallback>());
        services.AddHostedService(provider =>
        {
            var registry = provider.GetRequiredService<IntegrationEventRegistry>();
            var isMigrator = MigratorHost.IsMigrator(services);
            if (!isMigrator && registry.Handlers.Count > 0)
            {
                RequireInbox(provider);
            }

            return new MessageConsumer(provider, registry, isMigrator);
        });
    }

    // A host that runs handlers records them in the inbox (06 §4 step 4) and keeps dead letters where the transport cannot (06 §6).
    private static void RequireInbox(IServiceProvider provider)
    {
        var registered = provider.GetRequiredService<IServiceProviderIsService>();
        if (!registered.IsService(typeof(IInboxStore)) || !registered.IsService(typeof(IDeadLetterStore)))
        {
            throw new InvalidOperationException(
                "The host runs integration event handlers but has no inbox: call UseInbox<TContext>() in AddYafMessaging, from "
                + "YAF.Persistence.EfCore, with the unit-of-work context.");
        }
    }
}
