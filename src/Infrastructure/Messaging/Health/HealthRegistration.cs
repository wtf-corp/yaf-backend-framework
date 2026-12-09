using Microsoft.Extensions.DependencyInjection;

namespace YAF.Infrastructure.Messaging.Health;

// The topology and health checks (T24) register their services here; MessagingRegistration calls it once per host. Empty until then, so that
// the lanes of plan 0027 do not meet in one registration file.
internal static class HealthRegistration
{
    internal static void Add(IServiceCollection services) => ArgumentNullException.ThrowIfNull(services);
}
