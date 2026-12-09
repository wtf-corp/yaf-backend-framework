using Microsoft.Extensions.DependencyInjection;

namespace YAF.Infrastructure.Messaging.Consuming;

// The consumer runtime (T21–T23) registers its services here; MessagingRegistration calls it once per host. Empty until then, so that the
// lanes of plan 0027 do not meet in one registration file.
internal static class ConsumerRegistration
{
    internal static void Add(IServiceCollection services) => ArgumentNullException.ThrowIfNull(services);
}
