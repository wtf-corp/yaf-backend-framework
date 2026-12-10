using Microsoft.Extensions.DependencyInjection;

namespace YAF.Infrastructure.Messaging.Outbox;

// The publisher and the relay (T16–T20) register their services here; MessagingRegistration calls it once per host. Empty until then, so that
// the lanes of plan 0027 do not meet in one registration file.
internal static class OutboxEngineRegistration
{
    internal static void Add(IServiceCollection services) => ArgumentNullException.ThrowIfNull(services);
}
