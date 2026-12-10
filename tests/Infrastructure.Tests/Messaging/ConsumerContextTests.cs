using Infrastructure.Tests.Messaging.ConsumerFixtures;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Testing;

namespace Infrastructure.Tests.Messaging;

// 06 §4 step 3 and "Who a handler runs as"; 04 §6 (entry points that are not requests), §7 (the table, the last bullet); plan 0027, T21.
public sealed class ConsumerContextTests
{
    private static readonly TenantId s_tenant = TenantId.From(Guid.Parse("0193b2c4-0000-7000-8000-000000000001"));
    private static readonly CorrelationId s_correlation = CorrelationId.From(Guid.Parse("0193b2c4-2222-7000-8000-000000000004"));
    private static readonly PrincipalRef s_initiator = new(PrincipalKind.User, UserId.From(Guid.Parse("0192aa00-0000-7000-8000-000000000002")));

    [Fact]
    [Control("S7")]
    public async Task Handler_RunsAsTheSystemPrincipalWithTheEnvelopesTenantCorrelationAndInitiator()
    {
        using var host = await ConsumerHost.StartAsync(Ct).ConfigureAwait(true);

        await host.DeliverAsync(new SeatReleasedV1("Hall A"), s_tenant, s_correlation, s_initiator, Ct).ConfigureAwait(true);

        var context = host.Runs.All.Single(run => run.Consumer == "tests.seat-watch").Context;
        (context.Actor.Kind, context.Actor.Name, context.Actor.UserId).Should().Be((PrincipalKind.System, "consumer:tests.seat-watch", (UserId?)null));
        (context.TenantId, context.CorrelationId, context.Initiator).Should().Be(((TenantId?)s_tenant, s_correlation, s_initiator));
    }

    [Fact]
    public async Task Origin_IsIntegrationEvent()
    {
        using var host = await ConsumerHost.StartAsync(Ct).ConfigureAwait(true);

        await host.DeliverAsync(new SeatReleasedV1("Hall A"), s_tenant, s_correlation, s_initiator, Ct).ConfigureAwait(true);

        host.Runs.All.Select(run => run.Context.Origin).Should().Equal("integration-event", "integration-event");
    }

    [Fact]
    public async Task EnvelopeWithoutInitiator_GivesNone()
    {
        using var host = await ConsumerHost.StartAsync(Ct).ConfigureAwait(true);

        await host.DeliverAsync(new SeatReleasedV1("Hall A"), s_tenant, s_correlation, null, Ct).ConfigureAwait(true);

        host.Runs.All.Should().HaveCount(2).And.OnlyContain(run => run.Context.Initiator == null && run.Context.Actor.Kind == PrincipalKind.System);
    }

    [Fact]
    public async Task EachHandler_HasItsOwnScope()
    {
        using var host = await ConsumerHost.StartAsync(Ct).ConfigureAwait(true);

        await host.DeliverAsync(new SeatReleasedV1("Hall A"), s_tenant, s_correlation, s_initiator, Ct).ConfigureAwait(true);

        var runs = host.Runs.All;
        runs.Select(run => run.Consumer).Should().BeEquivalentTo("tests.seat-watch", "tests.seat-count");
        runs[0].Scope.Should().NotBeSameAs(runs[1].Scope);
        runs[1].Context.Actor.Name.Should().Be($"consumer:{runs[1].Consumer}");
    }

    [Fact]
    public async Task Handler_RunsInAUnitOfWork()
    {
        using var host = await ConsumerHost.StartAsync(Ct).ConfigureAwait(true);

        await host.DeliverAsync(new SeatReleasedV1("fail"), s_tenant, s_correlation, s_initiator, Ct).ConfigureAwait(true);

        (host.UnitOfWork.Commits, host.UnitOfWork.Rollbacks).Should().Be((1, 1));
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;
}
