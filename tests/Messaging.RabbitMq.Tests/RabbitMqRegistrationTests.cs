using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using YAF.Application;
using YAF.Application.Configuration;
using YAF.Infrastructure.Messaging;
using YAF.Messaging.RabbitMq;
using YAF.Testing.Integration;

namespace Messaging.RabbitMq.Tests;

// 06 §6 (one registration plus configuration, keyed DI); 12 §6 (transport reachable); 14 §1 (ConnectionStrings:rabbit); plan 0028, T18.
// Each test names its own service, so its exchange is its own.
[Trait("Category", "Docker")]
[Trait("Category", "Broker:RabbitMq")]
public sealed class RabbitMqRegistrationTests(YafRabbitMqFixture broker) : IClassFixture<YafRabbitMqFixture>, IAsyncDisposable
{
    private const string TransportCheck = "yaf.messaging.transport";

    private readonly List<IHost> _hosts = [];

    // The host's transport is read through MessagingOperations, which names a transport other than the in-memory one (YAF6001).
    [Fact]
    public void TransportFromConfiguration_RabbitMq_ResolvesTheRabbitMqTransport()
    {
        var host = Build("resolved", ("Messaging:Transport", "RabbitMq"), ("ConnectionStrings:rabbit", broker.ConnectionString));

        var resolve = () => MessagingOperations.For(host.Services);

        resolve.Should().Throw<InvalidOperationException>().WithMessage("The host's transport is rabbitmq;*");
        host.Services.GetRequiredService<RabbitMqConnection>().IsOpen.Should().BeFalse("nothing has used the transport yet");
    }

    // A sample service registers the transport and runs on InMemory alone; the broker is reachable, so an opened connection would show.
    [Fact]
    public async Task NotSelected_OpensNoConnection()
    {
        var ct = TestContext.Current.CancellationToken;
        var host = Build("unselected", ("Messaging:Transport", "InMemory"), ("ConnectionStrings:rabbit", broker.ConnectionString));

        await host.StartAsync(ct);
        var readiness = await ReadinessAsync(host, ct);
        await host.StopAsync(ct);

        readiness.Status.Should().Be(HealthStatus.Healthy);
        MessagingOperations.For(host.Services).Should().NotBeNull("the host's transport is the in-memory one");
        host.Services.GetRequiredService<RabbitMqConnection>().IsOpen.Should().BeFalse();
    }

    [Fact]
    public async Task SelectedWithoutConnectionString_FailsTheStartNamingIt()
    {
        var host = Build("unconnected", ("Messaging:Transport", "RabbitMq"));

        var start = () => host.StartAsync(TestContext.Current.CancellationToken);

        var failure = (await start.Should().ThrowAsync<OptionsValidationException>()).Which;
        failure.Failures.Should().ContainSingle().Which.Should().Contain("ConnectionStrings:rabbit");
    }

    // Healthy on the fixture's broker; unhealthy on a port where no broker listens (Messaging:Topology None, so the start asks it nothing).
    [Fact]
    public async Task Readiness_ReportsTheTransport()
    {
        var ct = TestContext.Current.CancellationToken;
        var reachable = Build("ready", ("Messaging:Transport", "RabbitMq"), ("ConnectionStrings:rabbit", broker.ConnectionString));
        var unreachable = Build(
            "unready", ("Messaging:Transport", "RabbitMq"), ("Messaging:Topology", "None"), ("ConnectionStrings:rabbit", "amqp://127.0.0.1:1/"));
        await reachable.StartAsync(ct);
        await unreachable.StartAsync(ct);

        var up = await ReadinessAsync(reachable, ct);
        var down = await ReadinessAsync(unreachable, ct);

        (up.Status, down.Status).Should().Be((HealthStatus.Healthy, HealthStatus.Unhealthy));
        reachable.Services.GetRequiredService<RabbitMqConnection>().IsOpen.Should().BeTrue();
    }

    [Fact]
    public void AddRabbitMq_Twice_RegistersOnce()
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });

        builder.AddYafMessaging(messaging => messaging.AddRabbitMq().AddRabbitMq().UseTransportFromConfiguration());
        builder.AddYafMessaging(messaging => messaging.AddRabbitMq());

        var services = builder.Services;
        services.Where(descriptor => descriptor.IsKeyedService && Equals(descriptor.ServiceKey, "RabbitMq"))
            .Should().ContainSingle();
        services.Where(descriptor => descriptor.ServiceType == typeof(RabbitMqConnection)).Should().ContainSingle();
        services.Where(descriptor => descriptor.ServiceType == typeof(RabbitMqStartupCheck)).Should().ContainSingle();
        using var host = builder.Build();
        host.Services.GetServices<IStartupCheck>().OfType<RabbitMqStartupCheck>().Should().ContainSingle();
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var host in _hosts)
        {
            if (host is IAsyncDisposable disposable)
            {
                await disposable.DisposeAsync().ConfigureAwait(false);
            }
            else
            {
                host.Dispose();
            }
        }
    }

    // A host of conference.<service> in Development (the fixture's broker speaks amqp://) that registers the transport through AddRabbitMq.
    private IHost Build(string service, params (string Key, string Value)[] settings)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
        builder.Configuration.AddInMemoryCollection([
            KeyValuePair.Create("Messaging:App", (string?)"conference"),
            KeyValuePair.Create("Messaging:Service", (string?)service),
            .. settings.Select(setting => KeyValuePair.Create(setting.Key, (string?)setting.Value)),
        ]);
        builder.Services.AddYafApplication(_ => { });
        builder.AddYafMessaging(messaging => messaging.AddRabbitMq().UseTransportFromConfiguration());
        var host = builder.Build();
        _hosts.Add(host);
        return host;
    }

    private static async Task<HealthReportEntry> ReadinessAsync(IHost host, CancellationToken ct) =>
        (await host.Services.GetRequiredService<HealthCheckService>().CheckHealthAsync(registration => registration.Name == TransportCheck, ct)
            .ConfigureAwait(false)).Entries[TransportCheck];
}
