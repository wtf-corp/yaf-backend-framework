using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using YAF.Application.Configuration;
using YAF.Infrastructure.Health;
using YAF.Infrastructure.Messaging.Outbox;

namespace YAF.Infrastructure.Messaging.Health;

// The topology check at start and the three health checks of messaging (12 §6; plan 0027, T24), each with the 2 s timeout of 12 §6;
// MessagingRegistration calls it once per host. The descriptors are read when the container is built, so a migrator worker added after
// AddYafMessaging is seen.
internal static class HealthRegistration
{
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(2);

    internal static void Add(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(provider => new TopologyStartup(provider, MigratorHost.IsMigrator(services)));
        services.AddSingleton<IStartupCheck>(provider => provider.GetRequiredService<TopologyStartup>());
        services.TryAddSingleton<OutboxBacklogMonitor>();
        services.AddHealthChecks()
            .Add(new HealthCheckRegistration(
                TransportHealthCheck.Name,
                provider => new TransportHealthCheck(provider, MigratorHost.IsMigrator(services), IsDevelopment(provider)),
                failureStatus: null,
                [YafHealthTags.Ready],
                s_timeout))
            .Add(new HealthCheckRegistration(
                TopologyHealthCheck.Name,
                provider => new TopologyHealthCheck(provider.GetRequiredService<TopologyStartup>(), IsDevelopment(provider)),
                failureStatus: null,
                [YafHealthTags.Startup],
                s_timeout))
            .Add(new HealthCheckRegistration(
                OutboxHealthCheck.Name,
                provider => new OutboxHealthCheck(
                    provider.GetRequiredService<OutboxBacklogMonitor>(),
                    provider.GetRequiredService<IOptions<OutboxOptions>>(),
                    provider.GetRequiredService<TimeProvider>(),
                    IsDevelopment(provider)),
                failureStatus: null,
                [YafHealthTags.Ready],
                s_timeout));
    }

    private static bool IsDevelopment(IServiceProvider provider) => provider.GetService<IHostEnvironment>()?.IsDevelopment() == true;
}
