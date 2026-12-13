using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using YAF.Application.Messaging;
using YAF.Application.Security.Protection;
using YAF.Infrastructure.Messaging.Envelopes;

namespace YAF.Infrastructure.Messaging.Outbox;

// The publisher and the relay (T16–T20) register their services here; MessagingRegistration calls it once per host, so that the lanes of
// plan 0027 do not meet in one registration file. The store the publisher writes to comes from UseOutbox (T29).
internal static class OutboxEngineRegistration
{
    internal static void Add(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<EnvelopeFactory>();
        services.TryAddSingleton<EnvelopeSerializer>();
        services.TryAddScoped<PayloadProtection>();
        services.TryAddSingleton<OutboxSignal>();
        services.TryAddSingleton<IOutboxSignal>(provider => provider.GetRequiredService<OutboxSignal>());

        // The relay's local signal alone, for the listener of a direct connection (plan 0028, T8): IOutboxSignal may be replaced by a
        // notifier that tells the other instances, which a notification received from them must not do.
        services.TryAddKeyedSingleton<IOutboxSignal>(OutboxServiceKeys.LocalSignal, (provider, _) => provider.GetRequiredService<OutboxSignal>());

        // The descriptors are read when the container is built, so a migrator worker added after AddYafMessaging is seen.
        services.AddHostedService(provider => new OutboxRelay(provider, MigratorHost.IsMigrator(services)));
    }

    // The publisher writes to the outbox, so a host without a store has none: it starts, and a service that injects the publisher there fails the
    // validation of the container (#1542). Called after every configure callback, as UseOutbox registers the store in one, of any call; a
    // publisher registered before is kept. A store registered after the last AddYafMessaging is not seen.
    internal static void AddPublisher(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (services.Any(descriptor => descriptor.ServiceType == typeof(IOutboxStore) && !descriptor.IsKeyedService))
        {
            services.TryAddScoped<IIntegrationEventPublisher, OutboxPublisher>();
        }
    }

    // The ring of purpose messaging is required once a registered event type is classified, so a host without one needs no such key (T17).
    // Called after the event types are registered, as Add is called before.
    internal static void RequireKeyRing(IServiceCollection services, IntegrationEventRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(registry);
        if (registry.EventTypes.Any(entry => entry.IsClassified))
        {
            services.AddYafKeyPurpose(KeyPurposes.Messaging);
        }
    }
}
