using System.Text;
using Infrastructure.Tests.Messaging.ConsumerFixtures;
using Microsoft.Extensions.Logging.Testing;
using YAF.Application.Context;
using YAF.Application.Messaging;
using YAF.Application.Security;
using YAF.Core.Ids;
using YAF.Infrastructure.Messaging.Transports;
using YAF.Testing;

namespace Infrastructure.Tests.Messaging;

// 06 §6 (no DeadLetter: yaf_inbox_dead, amendment of 2026-12-09); 05 §4 (row-level security, elevation); 09 §5; plan 0027, T22, owner's
// option (a) of 2026-12-09.
public sealed class DeadLetterFallbackTests
{
    private const string Reason = "inbox-dead-letter";

    private static readonly TenantId s_tenant = TenantId.From(Guid.Parse("0193b2c4-0000-7000-8000-000000000001"));
    private static readonly CorrelationId s_correlation = CorrelationId.From(Guid.Parse("0193b2c4-2222-7000-8000-000000000004"));

    [Fact]
    public async Task TransportWithoutDeadLetter_PoisonGoesToTheDeadLetterStoreAndIsAcked()
    {
        using var host = await ConsumerHost.StartAsync(Ct, deadLetter: false).ConfigureAwait(true);

        var settlement = await host.DeliverAsync(new SeatReleasedV1("poison"), s_tenant, s_correlation, null, Ct).ConfigureAwait(true);

        settlement.Kind.Should().Be(SettlementKind.Ack);
        var message = host.Inbox.DeadLetters.Should().ContainSingle().Subject.Message;
        (message.Consumer, message.Reason, message.Type, message.TenantId, message.DeliveryCount)
            .Should().Be(("tests.seat-watch", MessagingErrors.Poison.Code, "conference.catalog.seat-released.v1", s_tenant, 1));
        message.MessageId.Should().Be(MessageId.From(Guid.Parse("0193b2c4-1111-7000-8000-000000000021")));
    }

    [Fact]
    public async Task AtInboxMaxDeliveries_Too()
    {
        using var host = await ConsumerHost.StartAsync(Ct, deadLetter: false).ConfigureAwait(true);

        var before = await host.DeliverAsync(new SeatReleasedV1("fail"), s_tenant, s_correlation, null, Ct, deliveryCount: 9).ConfigureAwait(true);
        var at = await host.DeliverAsync(new SeatReleasedV1("fail"), s_tenant, s_correlation, null, Ct, deliveryCount: 10).ConfigureAwait(true);

        (before.Kind, at.Kind).Should().Be((SettlementKind.Retry, SettlementKind.Ack));
        var message = host.Inbox.DeadLetters.Should().ContainSingle().Subject.Message;
        (message.Consumer, message.Reason, message.DeliveryCount).Should().Be(("tests.seat-watch", "Inbox:MaxDeliveries", 10));
    }

    [Fact]
    public async Task MessageWithATenant_IsStoredInAScopeOfThatTenantWithoutElevation()
    {
        using var host = await ConsumerHost.StartAsync(Ct, deadLetter: false).ConfigureAwait(true);

        await host.DeliverAsync(new SeatReleasedV1("poison"), s_tenant, s_correlation, null, Ct).ConfigureAwait(true);

        var stored = host.Inbox.DeadLetters.Should().ContainSingle().Subject;
        (stored.ScopeTenant, stored.CrossTenant, stored.Actor.Kind, stored.Actor.Name).Should().Be((s_tenant, false, PrincipalKind.System, Reason));
    }

    [Fact]
    [Control("S4")]
    public async Task MessageWithoutATenant_IsStoredWithTheEmptyTenantIdUnderTheStandingElevation()
    {
        using var host = await ConsumerHost.StartAsync(Ct, deadLetter: false).ConfigureAwait(true);
        var body = Encoding.UTF8.GetBytes("""{"specversion":"1.0","id":"0193b2c4-1111-7000-8000-000000000022","type":"conference.catalog.seat-released.v1","data":{"room":"A"}}""");

        var settlement = await DeliverAsync(host, body).ConfigureAwait(true);

        settlement.Kind.Should().Be(SettlementKind.Ack);
        host.Runs.All.Should().BeEmpty();
        var stored = host.Inbox.DeadLetters.Should().ContainSingle().Subject;
        (stored.Message.TenantId, stored.ScopeTenant, stored.CrossTenant, stored.Actor.Name).Should().Be(((TenantId?)null, (TenantId?)null, true, Reason));
        (stored.Message.Consumer, stored.Message.Type).Should().Be(("conference.registrations", "conference.catalog.seat-released.v1"));
        SecurityEvents(host, SecurityEventTypes.TenantViolation).Should().ContainSingle();
    }

    [Fact]
    public async Task UnreadableEnvelope_IsStoredTheSameWay()
    {
        using var host = await ConsumerHost.StartAsync(Ct, deadLetter: false).ConfigureAwait(true);

        var settlement = await DeliverAsync(host, Encoding.UTF8.GetBytes("{ not json")).ConfigureAwait(true);

        settlement.Kind.Should().Be(SettlementKind.Ack);
        var stored = host.Inbox.DeadLetters.Should().ContainSingle().Subject;
        (stored.Message.TenantId, stored.Message.MessageId, stored.Message.Type, stored.CrossTenant).Should().Be(((TenantId?)null, (MessageId?)null, (string?)null, true));
        stored.Message.Envelope.ToArray().Should().Equal(Encoding.UTF8.GetBytes("{ not json"));
    }

    [Fact]
    public async Task Start_OnATransportWithoutDeadLetter_RecordsOneElevationWithReasonInboxDeadLetter()
    {
        using var host = await ConsumerHost.StartAsync(Ct, deadLetter: false).ConfigureAwait(true);
        await DeliverAsync(host, Encoding.UTF8.GetBytes("{ not json")).ConfigureAwait(true);
        await DeliverAsync(host, Encoding.UTF8.GetBytes("{ not json either")).ConfigureAwait(true);

        SecurityEvents(host, SecurityEventTypes.ElevationStarted).Should().ContainSingle()
            .Which.GetStructuredStateValue("Reason").Should().Be(Reason);
    }

    [Fact]
    public async Task Start_OnATransportWithDeadLetter_OpensNoElevation()
    {
        using var host = await ConsumerHost.StartAsync(Ct).ConfigureAwait(true);
        await DeliverAsync(host, Encoding.UTF8.GetBytes("{ not json")).ConfigureAwait(true);

        SecurityEvents(host, SecurityEventTypes.ElevationStarted).Should().BeEmpty();
        host.Inbox.DeadLetters.Should().BeEmpty();
    }

    [Fact]
    public async Task MigratorHost_OpensNoElevation()
    {
        using var host = await ConsumerHost.StartAsync(Ct, migrator: true, deadLetter: false).ConfigureAwait(true);

        SecurityEvents(host, SecurityEventTypes.ElevationStarted).Should().BeEmpty();
    }

    [Fact]
    public async Task TenantlessWrites_AreSerialised()
    {
        using var host = await ConsumerHost.StartAsync(Ct, deadLetter: false).ConfigureAwait(true);

        var settlements = await Task.WhenAll(Enumerable.Range(0, 4)
            .Select(i => Task.Run(() => DeliverAsync(host, Encoding.UTF8.GetBytes($"{{ not json {i}")).AsTask(), Ct))).ConfigureAwait(true);

        settlements.Should().OnlyContain(settlement => settlement.Kind == SettlementKind.Ack);
        host.Inbox.DeadLetters.Should().HaveCount(4);
        host.Inbox.MostWritesAtOnce.Should().Be(1);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ValueTask<Settlement> DeliverAsync(ConsumerHost host, byte[] body) => host.Transport.DeliverAsync(
        new IncomingMessage("0193b2c4-1111-7000-8000-000000000022", "conference.catalog.seat-released.v1", body, 1, DateTimeOffset.UnixEpoch), Ct);

    private static IEnumerable<FakeLogRecord> SecurityEvents(ConsumerHost host, string type) => host.Services.GetFakeLogCollector().GetSnapshot()
        .Where(record => record.Category == "YAF.Security" && record.GetStructuredStateValue("SecurityEventType") == type);
}
