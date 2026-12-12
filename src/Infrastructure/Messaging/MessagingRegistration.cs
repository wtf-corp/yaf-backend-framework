using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using YAF.Application.Configuration;
using YAF.Infrastructure.Messaging.Consuming;
using YAF.Infrastructure.Messaging.Health;
using YAF.Infrastructure.Messaging.InMemory;
using YAF.Infrastructure.Messaging.Outbox;

namespace YAF.Infrastructure.Messaging;

// What AddYafMessaging registers once per host: the three sections with their generated validators, the hand-written check of the required
// keys, the event registry, the warning about published event names (plan 0028, T5), and each lane's own registration file (plan 0027, T13).
internal static class MessagingRegistration
{
    // The host's event registry; registered with everything else on the first call, and returned as it is on a later one.
    internal static IntegrationEventRegistry Add(IServiceCollection services)
    {
        if (services.Where(descriptor => descriptor.ServiceType == typeof(IntegrationEventRegistry) && !descriptor.IsKeyedService)
            .Select(descriptor => descriptor.ImplementationInstance).OfType<IntegrationEventRegistry>().FirstOrDefault() is { } registered)
        {
            return registered;
        }

        var registry = new IntegrationEventRegistry();
        services.AddSingleton(registry);
        services.AddYafOptions<MessagingOptions>("Messaging");
        services.AddYafOptions<OutboxOptions>("Outbox");
        services.AddYafOptions<InboxOptions>("Inbox");

        // The descriptors are read when the container is built, so a migrator worker added after AddYafMessaging is seen (decision log of
        // 2026-12-09 on #1422).
        services.AddSingleton<IValidateOptions<MessagingOptions>>(_ => new MessagingOptionsValidation(MigratorHost.IsMigrator(services)));
        services.AddSingleton<IStartupCheck>(provider => new PublishedEventNames(provider, MigratorHost.IsMigrator(services)));
        InMemoryRegistration.Add(services);
        OutboxEngineRegistration.Add(services);
        ConsumerRegistration.Add(services);
        HealthRegistration.Add(services);
        return registry;
    }
}
