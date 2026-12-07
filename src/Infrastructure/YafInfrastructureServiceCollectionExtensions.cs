using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using YAF.Application.Security;
using YAF.Infrastructure.Configuration;
using YAF.Infrastructure.Cryptography;
using YAF.Infrastructure.Health;
using YAF.Infrastructure.Redaction;
using YAF.Infrastructure.Security;
using YAF.Infrastructure.Telemetry;

namespace YAF.Infrastructure;

/// <summary>Registers the infrastructure engines of YAF.</summary>
public static class YafInfrastructureServiceCollectionExtensions
{
    /// <summary>
    /// Registers the security event recorder (per scope) that completes, logs and counts each event with a <see cref="SecurityEventWriter"/>,
    /// as the default recorder of <c>AddYafApplication</c> does, and then hands the completed event to every registered
    /// <see cref="ISecurityEventSink"/>. It replaces the default recorder; a recorder of the host's
    /// own is kept. It registers YAF's redaction policy with <see cref="YafRedactionServiceCollectionExtensions.AddYafRedaction"/>, so a host
    /// started outside Development needs <c>Redaction:Hmac:Key</c>. When the host starts, after its startup checks, it logs once at Information
    /// the configuration fingerprint (event <c>ConfigurationFingerprint</c>) and the effective options of every section registered through
    /// <c>AddYafOptions</c> (event <c>EffectiveOptions</c>), written by the redacting formatter: a <c>[SecretData]</c> member masked, a
    /// personal one redacted, an unclassified string erased. The fingerprint is a hash of the effective options in which secret and personal
    /// values are masked, so changing one of them does not change it. It enables log enrichment with
    /// <see cref="YafTelemetryServiceCollectionExtensions.AddYafTelemetry"/>, so each record carries the execution context's values and the
    /// service's name and environment. It registers the <see cref="IHeartbeatRegistry"/> and the liveness health check, the only check it
    /// tags <see cref="YafHealthTags.Live"/> (timeout 2 s): unhealthy while a registered heartbeat has not beaten for three intervals. It
    /// registers a check tagged <see cref="YafHealthTags.Ready"/> (timeout 2 s) that is unhealthy once the host is stopping, so it needs the
    /// host's <c>IHostApplicationLifetime</c>. The endpoints are the app's. It registers the key rings' settings and their key provider with
    /// <see cref="YafEncryptionServiceCollectionExtensions.AddYafEncryption"/>. Calling it again registers nothing twice.
    /// </summary>
    /// <param name="services">The application's services.</param>
    /// <returns><paramref name="services"/>.</returns>
    /// <remarks>
    /// The recorder logs in category <c>YAF.Security</c> and counts <c>yaf.security.events</c> on meter <c>YAF.Infrastructure</c>, so the host
    /// must register logging and metrics, as every .NET host builder does. A sink that throws is logged and stops neither the other sinks nor
    /// the request. <see cref="TimeProvider.System"/> is registered only when no <see cref="TimeProvider"/> is registered yet.
    /// </remarks>
    /// <example>
    /// <code language="csharp">
    /// builder.Services.AddYafInfrastructure();
    /// builder.Services.AddSingleton&lt;ISecurityEventSink, IncidentToolSink&gt;();
    /// </code>
    /// </example>
    public static IServiceCollection AddYafInfrastructure(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        var recorder = services.LastOrDefault(descriptor => descriptor.ServiceType == typeof(ISecurityEventRecorder) && !descriptor.IsKeyedService);

        // The only recorder YAF.Application registers is its default one, which calls no sink.
        if (recorder is null || recorder.ImplementationType?.Assembly == typeof(ISecurityEventRecorder).Assembly)
        {
            services.Replace(ServiceDescriptor.Scoped<ISecurityEventRecorder, SecurityEventRecorder>());
        }

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, StartupDiagnostics>());
        AddLiveness(services);
        return services.AddYafRedaction().AddYafTelemetry().AddYafEncryption();
    }

    // The heartbeat registry, the one check tagged live and the shutdown check tagged ready, with the 2 s timeout of 12 §6; registered once.
    private static void AddLiveness(IServiceCollection services)
    {
        if (services.Any(descriptor => descriptor.ServiceType == typeof(HeartbeatRegistry)))
        {
            return;
        }

        services.AddSingleton<HeartbeatRegistry>();
        services.AddSingleton<IHeartbeatRegistry>(provider => provider.GetRequiredService<HeartbeatRegistry>());
        services.AddHealthChecks()
            .AddCheck<LivenessHealthCheck>(LivenessHealthCheck.Name, tags: [YafHealthTags.Live], timeout: TimeSpan.FromSeconds(2))
            .AddCheck<ShutdownHealthCheck>(ShutdownHealthCheck.Name, tags: [YafHealthTags.Ready], timeout: TimeSpan.FromSeconds(2));
    }
}
