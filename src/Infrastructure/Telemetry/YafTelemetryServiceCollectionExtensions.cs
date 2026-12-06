using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using YAF.Application.Configuration;

namespace YAF.Infrastructure.Telemetry;

/// <summary>Registers YAF's logging telemetry (<c>12</c> §2).</summary>
public static class YafTelemetryServiceCollectionExtensions
{
    /// <summary>
    /// Enables log enrichment (<c>12</c> §2 rule 7) and registers the application log enricher, so that each log record carries, on the record
    /// itself, the values of the execution context it was written in (<c>yaf.tenant_id</c>, <c>yaf.principal</c>, <c>yaf.initiator</c>,
    /// <c>yaf.correlation_id</c>, <c>yaf.origin</c>, from the enricher <c>AddYafApplication</c> registers) and the service's name and
    /// environment from its application metadata. The values are there even when a record is buffered and its scope has ended. It registers
    /// <see cref="TelemetryOptions"/>, bound from the section <c>Telemetry</c>; with <c>Telemetry:Sampling:Enabled</c> a record at
    /// <c>Information</c> or below written inside a trace that is not sampled is dropped (<c>12</c> §2 rule 8). <c>Warning</c> and above are
    /// never dropped. Calling it again registers nothing twice.
    /// </summary>
    /// <remarks>
    /// The service's name and environment come from <c>ApplicationMetadata</c>, which the host sets with <c>UseApplicationMetadata</c>, as the
    /// service defaults do. <c>AddYafInfrastructure</c> calls it.
    /// </remarks>
    /// <param name="services">The application's services.</param>
    /// <returns><paramref name="services"/>.</returns>
    /// <example>
    /// <code language="csharp">
    /// builder.Services.AddYafTelemetry();
    /// </code>
    /// </example>
    public static IServiceCollection AddYafTelemetry(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (services.Any(descriptor => descriptor.ServiceType == typeof(Registered)))
        {
            return services;
        }

        services.AddSingleton<Registered>();
        services.AddYafOptions<TelemetryOptions>(Section);
        services.AddLogging(logging => logging.EnableEnrichment().AddSampler<TraceBasedLogSampler>());
        return services.AddApplicationLogEnricher();
    }

    private const string Section = "Telemetry";

    // Follows the sampling decision of the current trace for Information and below, when Telemetry:Sampling:Enabled. The options are read
    // only for such a record, so that a record of the startup checks, which are Warning or above, never needs them.
    private sealed class TraceBasedLogSampler(IOptions<TelemetryOptions> options) : LoggingSampler
    {
        public override bool ShouldSample<TState>(in LogEntry<TState> logEntry)
            => logEntry.LogLevel >= LogLevel.Warning
                || Activity.Current is not { Recorded: false }
                || !options.Value.Sampling.Enabled;
    }

    // Marks the services AddYafTelemetry has already registered.
    private sealed class Registered;
}
