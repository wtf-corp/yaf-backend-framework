using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using YAF.Application.Messaging;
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
        services.TryAddScoped<IIntegrationEventPublisher, OutboxPublisher>();
    }
}
