using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using YAF.Application;
using YAF.Samples.Conference.Catalog.Infrastructure;
using YAF.Testing.Integration;

namespace YAF.Samples.Conference.Catalog.Api.IntegrationTests.Configuration;

// The catalog switches transports by configuration only (06 §6, §8 item 6; plan 0028, T20): it registers the RabbitMQ transport beside the
// in-memory one, and run on its own in Development it stays on the in-memory transport (ADR-0019 decision 4). The hosts are built, never
// started, so no broker is needed. The host's transport is read through MessagingOperations, since a test that names a transport is YAF6001.
public sealed class TransportSwitchTests
{
    [Fact]
    public void RabbitMqByConfiguration_RegistersTheRabbitMqTransport()
    {
        var builder = Builder(Environments.Production, ("Messaging:Transport", "RabbitMq"), ("ConnectionStrings:rabbit", "amqps://broker.example.test/"));

        builder.AddCatalogInfrastructure();
        using var host = builder.Build();
        var resolve = () => MessagingOperations.For(host.Services);

        builder.Services.Should().Contain(service => service.IsKeyedService && Equals(service.ServiceKey, "RabbitMq"));
        resolve.Should().Throw<InvalidOperationException>().WithMessage("The host's transport is rabbitmq;*");
    }

    // The API's committed appsettings.json and appsettings.Development.json, which the build copies next to the tests.
    [Fact]
    public void InMemoryByDefault_InDevelopment()
    {
        var builder = Builder(Environments.Development);
        builder.Configuration.SetBasePath(AppContext.BaseDirectory).AddJsonFile("appsettings.json").AddJsonFile("appsettings.Development.json");

        builder.AddCatalogInfrastructure();
        using var host = builder.Build();

        MessagingOperations.For(host.Services).Should().NotBeNull("the host's transport is the in-memory one");
    }

    private static HostApplicationBuilder Builder(string environment, params (string Key, string Value)[] settings)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = environment });
        builder.Configuration.AddInMemoryCollection([
            KeyValuePair.Create("Messaging:App", (string?)"conference"),
            KeyValuePair.Create("Messaging:Service", (string?)"catalog"),
            .. settings.Select(setting => KeyValuePair.Create(setting.Key, (string?)setting.Value)),
        ]);
        builder.Services.AddYafApplication(_ => { });
        return builder;
    }
}
