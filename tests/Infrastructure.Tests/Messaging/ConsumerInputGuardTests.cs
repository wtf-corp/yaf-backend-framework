using Infrastructure.Tests.Messaging.ConsumerFixtures;
using YAF.Application.Input;
using YAF.Core.Ids;
using YAF.Infrastructure.Messaging.Transports;
using YAF.Testing;

namespace Infrastructure.Tests.Messaging;

// 06 §4 step 2, §8 identity 4 (a payload with a control character is dead-lettered unchanged); 09 §7 (input guard); plan 0027, T63.
[Control("S2")]
public sealed class ConsumerInputGuardTests
{
    private static readonly TenantId s_tenant = TenantId.From(Guid.Parse("0193b2c4-0000-7000-8000-000000000001"));
    private static readonly CorrelationId s_correlation = CorrelationId.From(Guid.Parse("0193b2c4-2222-7000-8000-000000000004"));

    [Fact]
    public async Task ControlCharacter_IsDeadLetteredUnchangedWithInputInvalidCharacters()
    {
        using var host = await ConsumerHost.StartAsync(Ct).ConfigureAwait(true);

        var settlement = await host.DeliverAsync(new SeatReleasedV1("Hall\u0007A"), s_tenant, s_correlation, null, Ct).ConfigureAwait(true);

        (settlement.Kind, settlement.Reason).Should().Be((SettlementKind.DeadLetter, InputErrors.InvalidCharacters.Code));
        host.Runs.All.Should().BeEmpty();
        (host.UnitOfWork.Commits, host.UnitOfWork.Rollbacks).Should().Be((0, 0));
    }

    [Fact]
    public async Task Text_SuchAsALessThanSign_ReachesTheHandler()
    {
        using var host = await ConsumerHost.StartAsync(Ct).ConfigureAwait(true);

        var settlement = await host.DeliverAsync(new SeatReleasedV1("a < b & c > d"), s_tenant, s_correlation, null, Ct).ConfigureAwait(true);

        settlement.Kind.Should().Be(SettlementKind.Ack);
        host.Runs.All.Should().HaveCount(2);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;
}
