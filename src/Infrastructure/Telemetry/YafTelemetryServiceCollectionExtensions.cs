using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace YAF.Infrastructure.Telemetry;

/// <summary>Registers YAF's logging telemetry (<c>12</c> §2).</summary>
public static class YafTelemetryServiceCollectionExtensions
{
    /// <summary>
    /// Enables log enrichment (<c>12</c> §2 rule 7) and registers the application log enricher, so that each log record carries, on the record
    /// itself, the values of the execution context it was written in (<c>yaf.tenant_id</c>, <c>yaf.principal</c>, <c>yaf.initiator</c>,
    /// <c>yaf.correlation_id</c>, <c>yaf.origin</c>, from the enricher <c>AddYafApplication</c> registers) and the service's name and
    /// environment from its application metadata. The values are there even when a record is buffered and its scope has ended. Calling it
    /// again registers nothing twice.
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
        services.AddLogging(logging => logging.EnableEnrichment());
        return services.AddApplicationLogEnricher();
    }

    // Marks the services AddYafTelemetry has already registered.
    private sealed class Registered;
}
