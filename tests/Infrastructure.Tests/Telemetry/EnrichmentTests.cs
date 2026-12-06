using System.Security.Cryptography;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Enrichment;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using YAF.Application;
using YAF.Infrastructure;
using YAF.Infrastructure.Telemetry;

namespace Infrastructure.Tests.Telemetry;

// 12 §2 rule 7; plan 0020, T25. The service's metadata is on the record itself, and the execution context's enricher (T15) is one of the
// enrichers. A record written inside a real execution context is proven where an entry point begins one (T37, the sample).
public sealed partial class EnrichmentTests
{
    private const string ServiceName = "catalog";
    private const string EnvironmentName = "Staging";

    [Fact]
    public void AddYafTelemetry_RegistersTheExecutionContextEnricher()
    {
        using var provider = Build(services => services.AddYafTelemetry());

        provider.GetServices<ILogEnricher>().Select(enricher => enricher.GetType().Name).Should().ContainSingle()
            .Which.Should().Be("ExecutionContextLogEnricher");
        provider.GetServices<IStaticLogEnricher>().Should().ContainSingle();
    }

    [Fact]
    public void Logging_CarriesTheServiceEnricherValues()
    {
        using var provider = Build(services => services.AddYafTelemetry().AddYafTelemetry());

        var logger = Logger(provider);
        Imported(logger, 3);

        provider.GetServices<IStaticLogEnricher>().Should().ContainSingle();
        var record = provider.GetFakeLogCollector().GetSnapshot().Should().ContainSingle().Subject;
        record.GetStructuredStateValue(ApplicationEnricherTags.ApplicationName).Should().Be(ServiceName);
        record.GetStructuredStateValue(ApplicationEnricherTags.EnvironmentName).Should().Be(EnvironmentName);
        record.GetStructuredStateValue("yaf.correlation_id").Should().BeNull();
    }

    [Fact]
    public async Task AddYafInfrastructure_EnablesEnrichment()
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Production });
        builder.Configuration.AddInMemoryCollection([
            KeyValuePair.Create("Redaction:Hmac:Key", (string?)Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))),
            KeyValuePair.Create("Redaction:Hmac:KeyId", (string?)"1"),
        ]);
        builder.Logging.AddFakeLogging();
        builder.Services.AddApplicationMetadata(Metadata);
        builder.Services.AddYafApplication(_ => { });
        builder.Services.AddYafInfrastructure();
        using var host = builder.Build();
        await host.StartAsync(TestContext.Current.CancellationToken);

        var logger = Logger(host.Services);
        Imported(logger, 3);

        var record = host.Services.GetFakeLogCollector().GetSnapshot().Should().ContainSingle(record => record.Id.Id == 9101).Subject;
        record.GetStructuredStateValue(ApplicationEnricherTags.ApplicationName).Should().Be(ServiceName);
        record.GetStructuredStateValue(ApplicationEnricherTags.EnvironmentName).Should().Be(EnvironmentName);
        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    [LoggerMessage(EventId = 9101, Level = LogLevel.Information, Message = "Imported {count} sessions")]
    private static partial void Imported(ILogger logger, int count);

    private static void Metadata(Microsoft.Extensions.AmbientMetadata.ApplicationMetadata metadata)
    {
        metadata.ApplicationName = ServiceName;
        metadata.EnvironmentName = EnvironmentName;
    }

    private static ServiceProvider Build(Action<IServiceCollection> configure)
    {
        var services = new ServiceCollection()
            .AddLogging(logging => logging.AddFakeLogging())
            .AddApplicationMetadata(Metadata)
            .AddYafApplication(_ => { });
        configure(services);
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    }

    private static ILogger Logger(IServiceProvider provider)
        => provider.GetRequiredService<ILoggerFactory>().CreateLogger("Infrastructure.Tests.Telemetry");
}
