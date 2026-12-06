using System.Security.Cryptography;
using Microsoft.Extensions.Compliance.Redaction;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Enrichment;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using YAF.Application;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Infrastructure;
using YAF.Infrastructure.Telemetry;
using YAF.Testing;

namespace Infrastructure.Tests.Telemetry;

// 12 §2 rule 7; plan 0020, T25. The execution context's values and the service's metadata are on the record itself, not only in a scope.
public sealed partial class EnrichmentTests
{
    private const string ServiceName = "catalog";
    private const string EnvironmentName = "Staging";

    private static readonly TenantId s_tenant = TenantId.From(Guid.Parse("8a1c2e3f-4b5d-4e6f-9a7b-1c2d3e4f5a01"));
    private static readonly CorrelationId s_correlation = CorrelationId.From(Guid.Parse("b2c3d4e5-f6a7-4b8c-9d0e-1f2a3b4c5d02"));

    [Fact]
    public void Logging_InsideAContext_RecordCarriesTheEnrichedValues()
    {
        using var provider = Build(services => services.AddYafTelemetry());
        var context = FakeExecutionContext.ForSystem("import-sessions", s_tenant).WithCorrelation(s_correlation);
        var values = new ExecutionContextLogValues(context, provider.GetRequiredService<IRedactorProvider>());
        var logger = Logger(provider);

        using (logger.BeginScope(values))
        {
            Imported(logger, 3);
        }

        var record = provider.GetFakeLogCollector().GetSnapshot().Should().ContainSingle().Subject;
        record.GetStructuredStateValue("yaf.tenant_id").Should().Be(s_tenant.ToString());
        record.GetStructuredStateValue("yaf.principal").Should().Be(values.Single(pair => pair.Key == "yaf.principal").Value as string)
            .And.StartWith("system:");
        record.GetStructuredStateValue("yaf.correlation_id").Should().Be(s_correlation.ToString());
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
