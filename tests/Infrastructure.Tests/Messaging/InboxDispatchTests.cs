using Infrastructure.Tests.Messaging.ConsumerFixtures;
using YAF.Application.Messaging;
using YAF.Core.Ids;
using YAF.Infrastructure.Messaging.Transports;

namespace Infrastructure.Tests.Messaging;

// 06 §4 steps 4 and 5 (the inbox, MessagingErrors.Poison), §8 inbox 1–3; plan 0027, T22.
public sealed class InboxDispatchTests
{
    private static readonly TenantId s_tenant = TenantId.From(Guid.Parse("0193b2c4-0000-7000-8000-000000000001"));
    private static readonly CorrelationId s_correlation = CorrelationId.From(Guid.Parse("0193b2c4-2222-7000-8000-000000000004"));
    private static readonly MessageId s_message = MessageId.From(Guid.Parse("0193b2c4-1111-7000-8000-000000000021"));

    [Fact]
    public async Task SecondDelivery_SkipsTheHandlerAndAcks()
    {
        using var host = await ConsumerHost.StartAsync(Ct).ConfigureAwait(true);
        await host.DeliverAsync(new SeatReleasedV1("Hall A"), s_tenant, s_correlation, null, Ct).ConfigureAwait(true);

        var settlement = await host.DeliverAsync(new SeatReleasedV1("Hall A"), s_tenant, s_correlation, null, Ct, deliveryCount: 2).ConfigureAwait(true);

        settlement.Kind.Should().Be(SettlementKind.Ack);
        host.Runs.All.Should().HaveCount(2);
    }

    [Fact]
    public async Task InboxRecord_IsMadeInsideTheHandlersUnitOfWork()
    {
        using var host = await ConsumerHost.StartAsync(Ct).ConfigureAwait(true);

        var settlement = await host.DeliverAsync(new SeatReleasedV1("fail"), s_tenant, s_correlation, null, Ct).ConfigureAwait(true);

        // The fake inbox refuses a record outside a unit of work; the failed handler's record went with its rollback.
        settlement.Kind.Should().Be(SettlementKind.Retry);
        host.Inbox.Handled.Should().BeEquivalentTo([("tests.seat-count", s_message)]);
        (host.UnitOfWork.Commits, host.UnitOfWork.Rollbacks).Should().Be((1, 1));
    }

    [Fact]
    public async Task TwoHandlers_OneFails_TheOtherIsNotRunAgainOnRedelivery()
    {
        using var host = await ConsumerHost.StartAsync(Ct).ConfigureAwait(true);
        await host.DeliverAsync(new SeatReleasedV1("fail"), s_tenant, s_correlation, null, Ct).ConfigureAwait(true);

        var settlement = await host.DeliverAsync(new SeatReleasedV1("fail"), s_tenant, s_correlation, null, Ct, deliveryCount: 2).ConfigureAwait(true);

        settlement.Kind.Should().Be(SettlementKind.Retry);
        host.Runs.All.Select(run => run.Consumer).Should().BeEquivalentTo(["tests.seat-watch", "tests.seat-count", "tests.seat-watch"]);
    }

    [Fact]
    public async Task Poison_IsDeadLetteredAtOnce()
    {
        using var host = await ConsumerHost.StartAsync(Ct).ConfigureAwait(true);

        var settlement = await host.DeliverAsync(new SeatReleasedV1("poison"), s_tenant, s_correlation, null, Ct).ConfigureAwait(true);

        settlement.Kind.Should().Be(SettlementKind.DeadLetter);
        settlement.Reason.Should().Be(MessagingErrors.Poison.Code);
        host.Inbox.DeadLetters.Should().BeEmpty();
    }

    [Fact]
    public async Task HostWithoutUseInbox_FailsTheStartWhenItHasAHandler()
    {
        var start = () => ConsumerHost.StartAsync(Ct, inbox: false);

        (await start.Should().ThrowAsync<InvalidOperationException>().ConfigureAwait(true)).Which.Message.Should().Contain("UseInbox");
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;
}
