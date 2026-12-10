using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using YAF.Infrastructure.Messaging.Transports;

namespace YAF.Infrastructure.Messaging.InMemory;

// Registers the in-memory transport under its key, one instance per host (T15); MessagingRegistration calls it once per host.
internal static class InMemoryRegistration
{
    internal static void Add(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddKeyedSingleton<IMessageTransport, InMemoryTransport>(InMemoryTransport.Key);
    }
}
