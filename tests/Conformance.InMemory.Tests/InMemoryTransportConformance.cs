using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using YAF.Infrastructure;
using YAF.Infrastructure.Messaging;
using YAF.Infrastructure.Messaging.Transports;
using YAF.Testing.Integration;

namespace Conformance.InMemory.Tests;

// The transport conformance suite over the in-memory transport (06 §6.2, §8; 15 §6; plan 0027, T40). The transport comes from a host of
// its own per case, built as an app builds one, with Messaging:Transport=InMemory; it is resolved by its key, without internals.
public sealed class InMemoryTransportConformance : TransportConformance, IDisposable
{
    private const int Deliveries = 3;

    private readonly List<IHost> _hosts = [];

    protected override TransportCapabilities Capabilities => TransportCapabilities.Ordering | TransportCapabilities.Deduplication
        | TransportCapabilities.NativeDelay | TransportCapabilities.LongDelay | TransportCapabilities.Batching | TransportCapabilities.DeadLetter;

    protected override int MaxDeliveries => Deliveries;

    public void Dispose() => _hosts.ForEach(host => host.Dispose());

    protected override ValueTask<IMessageTransport> CreateTransportAsync(string app, string service, CancellationToken ct)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = "Testing" });
        builder.Configuration.AddInMemoryCollection([
            KeyValuePair.Create("Messaging:App", (string?)app),
            KeyValuePair.Create("Messaging:Service", (string?)service),
            KeyValuePair.Create("Messaging:Transport", (string?)"InMemory"),
            KeyValuePair.Create("Messaging:InMemory:MaxDeliveries", (string?)$"{Deliveries}"),
        ]);
        builder.Services.AddYafInfrastructure();
        builder.AddYafMessaging(_ => { });
        var host = builder.Build();
        _hosts.Add(host);
        return ValueTask.FromResult(host.Services.GetRequiredKeyedService<IMessageTransport>("InMemory"));
    }
}
