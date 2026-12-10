using Microsoft.Extensions.DependencyInjection;

namespace YAF.Infrastructure.Messaging.InMemory;

// The in-memory transport (T15, T62) registers its services here; MessagingRegistration calls it once per host. Empty until then, so that
// the lanes of plan 0027 do not meet in one registration file.
internal static class InMemoryRegistration
{
    internal static void Add(IServiceCollection services) => ArgumentNullException.ThrowIfNull(services);
}
