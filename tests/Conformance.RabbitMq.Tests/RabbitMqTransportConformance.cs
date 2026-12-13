using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using YAF.Infrastructure;
using YAF.Infrastructure.Messaging;
using YAF.Infrastructure.Messaging.Transports;
using YAF.Messaging.RabbitMq;
using YAF.Testing.Integration;
using Xunit;

namespace Conformance.RabbitMq.Tests;

// The transport conformance suite over the RabbitMQ transport (06 §6.2, §8 item 5; 15 §6; plan 0028, T19, deviation 5). The broker is the
// container of YafRabbitMqFixture; each case's transport comes from a host of its own in Development (the container speaks amqp://), built
// as an app builds one, with Messaging:Transport=RabbitMq through AddRabbitMq, and is resolved by its key, without internals. A short
// retry delay keeps the delivery-limit case within the suite's timeout.
[Trait("Category", "Docker")]
[Trait("Category", "Broker:RabbitMq")]
public sealed class RabbitMqTransportConformance(YafRabbitMqFixture broker) : TransportConformance, IClassFixture<YafRabbitMqFixture>, IAsyncDisposable
{
    private const int Deliveries = 3;

    private readonly List<IHost> _hosts = [];

    protected override TransportCapabilities Capabilities => TransportCapabilities.Ordering | TransportCapabilities.DeadLetter;

    protected override int MaxDeliveries => Deliveries;

    public async ValueTask DisposeAsync()
    {
        foreach (var host in _hosts)
        {
            await ((IAsyncDisposable)host).DisposeAsync().ConfigureAwait(false);
        }
    }

    protected override ValueTask<IMessageTransport> CreateTransportAsync(string app, string service, CancellationToken ct)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
        builder.Configuration.AddInMemoryCollection([
            KeyValuePair.Create("Messaging:App", (string?)app),
            KeyValuePair.Create("Messaging:Service", (string?)service),
            KeyValuePair.Create("Messaging:Transport", (string?)"RabbitMq"),
            KeyValuePair.Create("Messaging:RabbitMq:MaxDeliveries", (string?)$"{Deliveries}"),
            KeyValuePair.Create("Messaging:RabbitMq:RetryDelay", (string?)"00:00:00.100"),
            KeyValuePair.Create("ConnectionStrings:rabbit", (string?)broker.ConnectionString),
        ]);
        builder.Services.AddYafInfrastructure();
        builder.AddYafMessaging(messaging => messaging.AddRabbitMq().UseTransportFromConfiguration());
        var host = builder.Build();
        _hosts.Add(host);
        return ValueTask.FromResult(host.Services.GetRequiredKeyedService<IMessageTransport>("RabbitMq"));
    }

    protected override ValueTask<IReadOnlyList<string>> ReadDeadLetteredIdsAsync(IMessageTransport transport, string queue, CancellationToken ct) =>
        RabbitMqBroker.ReadDeadLetteredIdsAsync(broker.ConnectionString, queue, ct);
}
