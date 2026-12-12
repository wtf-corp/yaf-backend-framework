using System.Text;
using System.Text.Json.Nodes;
using Infrastructure.Tests.Messaging.ConsumerFixtures;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Testing;
using YAF.Application;
using YAF.Application.Security;
using YAF.Application.Telemetry;
using YAF.Core.Ids;
using YAF.Infrastructure.Messaging;
using YAF.Infrastructure.Messaging.Consuming;
using YAF.Infrastructure.Messaging.Envelopes;
using YAF.Infrastructure.Messaging.Transports;
using YAF.Testing;

namespace Infrastructure.Tests.Messaging;

// 06 §4 step 1 (the policy for messages that cannot be handled); 09 §5 (a message for an unknown tenant, amendment of 2026-12-09); plan 0027,
// T63.
[Control("S2")]
public sealed class ConsumerPolicyTests
{
    private const string Room = "Hall-Secret-7f3e";

    [Fact]
    public async Task UnreadableEnvelope_IsDeadLetteredWithAReason()
    {
        using var host = await ConsumerHost.StartAsync(Ct).ConfigureAwait(true);

        var settlement = await DeliverAsync(host, Encoding.UTF8.GetBytes("{ not json")).ConfigureAwait(true);

        settlement.Kind.Should().Be(SettlementKind.DeadLetter);
        settlement.Reason.Should().NotBeNullOrWhiteSpace();
        host.Runs.All.Should().BeEmpty();
    }

    [Fact]
    public async Task UnknownType_IsAcknowledged()
    {
        using var host = await ConsumerHost.StartAsync(Ct).ConfigureAwait(true);

        var settlement = await DeliverAsync(host, Envelope(host, json => json["type"] = "conference.catalog.room-painted.v1")).ConfigureAwait(true);

        settlement.Kind.Should().Be(SettlementKind.Ack);
        host.Runs.All.Should().BeEmpty();
    }

    [Fact]
    public async Task PayloadThatDoesNotBind_IsDeadLettered()
    {
        using var host = await ConsumerHost.StartAsync(Ct).ConfigureAwait(true);

        var settlement = await DeliverAsync(host, Envelope(host, json => json["data"]!["room"] = 42)).ConfigureAwait(true);

        settlement.Kind.Should().Be(SettlementKind.DeadLetter);
        host.Runs.All.Should().BeEmpty();
        TenantViolations(host).Should().BeEmpty();
    }

    // A JSON path holds the body's dictionary keys (plan 0029, T4): the settlement's reason and log 5010 name the type only.
    [Fact]
    public async Task PayloadThatDoesNotBind_ReasonNamesNoPath()
    {
        using var host = await ConsumerHost.StartAsync(Ct).ConfigureAwait(true);
        const string Expected = "The data of conference.catalog.seat-released.v1 does not bind.";

        var settlement = await DeliverAsync(host, Envelope(host, json => json["data"]!["room"] = 42)).ConfigureAwait(true);

        settlement.Reason.Should().Be(Expected);
        host.Services.GetFakeLogCollector().GetSnapshot().Should().ContainSingle(record => record.Id.Id == TelemetryCatalog.MessageDeadLettered)
            .Which.GetStructuredStateValue("Reason").Should().Be(Expected);
    }

    [Fact]
    public async Task MissingTenant_IsDeadLetteredWithATenantViolation()
    {
        using var host = await ConsumerHost.StartAsync(Ct).ConfigureAwait(true);

        var settlement = await DeliverAsync(host, Envelope(host, json => json.Remove("yaftenant"))).ConfigureAwait(true);

        settlement.Kind.Should().Be(SettlementKind.DeadLetter);
        host.Runs.All.Should().BeEmpty();
        TenantViolations(host).Should().ContainSingle();
    }

    [Fact]
    public async Task TenantThatIsNotATenantId_Too()
    {
        using var host = await ConsumerHost.StartAsync(Ct).ConfigureAwait(true);

        var settlement = await DeliverAsync(host, Envelope(host, json => json["yaftenant"] = "tenant-a")).ConfigureAwait(true);

        settlement.Kind.Should().Be(SettlementKind.DeadLetter);
        host.Runs.All.Should().BeEmpty();
        TenantViolations(host).Should().ContainSingle();
    }

    [Fact]
    public async Task TenantThatIsTheEmptyId_Too()
    {
        using var host = await ConsumerHost.StartAsync(Ct).ConfigureAwait(true);

        var settlement = await DeliverAsync(host, Envelope(host, json => json["yaftenant"] = Guid.Empty.ToString())).ConfigureAwait(true);

        settlement.Kind.Should().Be(SettlementKind.DeadLetter);
        host.Runs.All.Should().BeEmpty();
        TenantViolations(host).Should().ContainSingle();
    }

    [Fact]
    public async Task DeadLetterReason_HoldsNoPayload()
    {
        using var host = await ConsumerHost.StartAsync(Ct).ConfigureAwait(true);
        JsonObject[] bodies =
        [
            Envelope(host, json => json["data"]!["room"] = 42),
            Envelope(host, json => json["data"]!.AsObject().Remove("room")),
            Envelope(host, json => json["yaftenant"] = Room),
            Envelope(host, json => json["specversion"] = Room),
            Envelope(host, json => json["data"]!["room"] = Room + "\u0007"),
        ];

        foreach (var body in bodies)
        {
            var settlement = await DeliverAsync(host, body).ConfigureAwait(true);

            settlement.Kind.Should().Be(SettlementKind.DeadLetter);
            settlement.Reason.Should().NotContain(Room).And.NotContain("42").And.NotContain("\u0007");
        }

        host.Services.GetFakeLogCollector().GetSnapshot().Should().NotContain(record => record.Message.Contains(Room, StringComparison.Ordinal)
            || record.Message.Contains('\u0007', StringComparison.Ordinal));
    }

    // 06 §6 (topology model); plan 0028, T26, deviation 10: the subscription tells the transport what to do with its queue and bindings.
    [Theory]
    [InlineData("Validate", TopologyMode.Validate)]
    [InlineData(null, TopologyMode.Provision)]
    public async Task Subscription_CarriesTheConfiguredTopology(string? topology, TopologyMode expected)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Production });
        builder.Configuration.AddInMemoryCollection([
            KeyValuePair.Create("Messaging:App", (string?)"conference"),
            KeyValuePair.Create("Messaging:Service", (string?)"registrations"),
            KeyValuePair.Create("Messaging:Transport", (string?)CapturingTransport.Key),
            .. topology is null ? Array.Empty<KeyValuePair<string, string?>>() : [KeyValuePair.Create("Messaging:Topology", (string?)topology)],
        ]);
        builder.Services.AddYafApplication(_ => { });
        builder.Services.AddSingleton<FakeUnitOfWork>().AddSingleton(provider => new InMemoryInboxStore(provider.GetRequiredService<FakeUnitOfWork>()))
            .AddSingleton<IInboxStore>(provider => provider.GetRequiredService<InMemoryInboxStore>())
            .AddScoped(provider => provider.GetRequiredService<InMemoryInboxStore>().DeadLettersOf(provider));
        var transport = new CapturingTransport();
        builder.Services.AddKeyedSingleton<IMessageTransport>(CapturingTransport.Key, transport);
        builder.AddYafMessaging(messaging => messaging.AddHandlersFrom<ConsumerHost>().UseTransportFromConfiguration());
        using var host = builder.Build();

        await host.StartAsync(Ct).ConfigureAwait(true);

        transport.Specs.Should().ContainSingle().Which.Topology.Should().Be(expected);
    }

    [Fact]
    public void SubscriptionSpec_TopologyDefaultsToProvision() =>
        new SubscriptionSpec("conference.registrations", ["conference.catalog.events"], ["conference.catalog.seat-released.v1"], 1, ordered: false)
            .Topology.Should().Be(TopologyMode.Provision);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // A readable envelope of SeatReleasedV1 for Room, changed by edit.
    private static JsonObject Envelope(ConsumerHost host, Action<JsonObject> edit)
    {
        var envelope = new Envelope(MessageId.From(Guid.Parse("0193b2c4-1111-7000-8000-000000000063")), "urn:yaf:conference:catalog",
            "conference.catalog.seat-released.v1", new DateTimeOffset(2026, 12, 10, 9, 0, 0, TimeSpan.Zero),
            TenantId.From(Guid.Parse("0193b2c4-0000-7000-8000-000000000001")), CorrelationId.From(Guid.Parse("0193b2c4-2222-7000-8000-000000000004")),
            new SeatReleasedV1(Room));
        var json = JsonNode.Parse(new EnvelopeSerializer(host.Services.GetRequiredService<IntegrationEventRegistry>()).Write(envelope))!.AsObject();
        edit(json);
        return json;
    }

    private static ValueTask<Settlement> DeliverAsync(ConsumerHost host, JsonObject envelope) =>
        DeliverAsync(host, Encoding.UTF8.GetBytes(envelope.ToJsonString()));

    private static ValueTask<Settlement> DeliverAsync(ConsumerHost host, byte[] body) => host.Transport.DeliverAsync(
        new IncomingMessage("0193b2c4-1111-7000-8000-000000000063", "conference.catalog.seat-released.v1", body, 1, DateTimeOffset.UnixEpoch), Ct);

    private static IEnumerable<FakeLogRecord> TenantViolations(ConsumerHost host) => host.Services.GetFakeLogCollector().GetSnapshot()
        .Where(record => record.Category == "YAF.Security" && record.GetStructuredStateValue("SecurityEventType") == SecurityEventTypes.TenantViolation);
}
