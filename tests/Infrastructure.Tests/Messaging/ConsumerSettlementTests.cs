using Infrastructure.Tests.Messaging.ConsumerFixtures;
using Microsoft.Extensions.Logging.Testing;
using YAF.Application.Telemetry;
using YAF.Core.Ids;
using YAF.Infrastructure.Messaging.Transports;

namespace Infrastructure.Tests.Messaging;

// 06 §4 step 5 (settlement), §6 (topology model); 04 §3 (amendment of 2026-11-28: logged once, by the entry point); plan 0027, T21.
public sealed class ConsumerSettlementTests
{
    private static readonly TenantId s_tenant = TenantId.From(Guid.Parse("0193b2c4-0000-7000-8000-000000000001"));
    private static readonly CorrelationId s_correlation = CorrelationId.From(Guid.Parse("0193b2c4-2222-7000-8000-000000000004"));

    [Fact]
    public async Task AllHandlersSucceed_Acks()
    {
        using var host = await ConsumerHost.StartAsync(Ct).ConfigureAwait(true);

        var settlement = await host.DeliverAsync(new SeatReleasedV1("Hall A"), s_tenant, s_correlation, null, Ct).ConfigureAwait(true);

        settlement.Kind.Should().Be(SettlementKind.Ack);
        host.Runs.All.Should().HaveCount(2);
    }

    [Fact]
    public async Task HandlerFailure_AsksForRetry()
    {
        using var host = await ConsumerHost.StartAsync(Ct).ConfigureAwait(true);

        var settlement = await host.DeliverAsync(new SeatReleasedV1("fail"), s_tenant, s_correlation, null, Ct).ConfigureAwait(true);

        settlement.Kind.Should().Be(SettlementKind.Retry);
    }

    [Fact]
    public async Task HandlerException_AsksForRetryAndIsLoggedOnceByType()
    {
        using var host = await ConsumerHost.StartAsync(Ct).ConfigureAwait(true);

        var settlement = await host.DeliverAsync(new SeatReleasedV1("throw"), s_tenant, s_correlation, null, Ct).ConfigureAwait(true);

        settlement.Kind.Should().Be(SettlementKind.Retry);
        var record = host.Services.GetFakeLogCollector().GetSnapshot().Should().ContainSingle(record => record.Exception != null).Subject;
        record.Id.Id.Should().Be(TelemetryCatalog.MessageHandlerFailed);
        (record.GetStructuredStateValue("ExceptionType"), record.GetStructuredStateValue("Consumer"))
            .Should().Be((typeof(InvalidOperationException).ToString(), "tests.seat-watch"));
    }

    [Fact]
    public async Task OneSubscriptionPerService_IsBoundToTheTopicsOfItsHandlers()
    {
        using var host = await ConsumerHost.StartAsync(Ct).ConfigureAwait(true);

        var spec = host.Transport.Specs.Should().ContainSingle().Subject;

        spec.Queue.Should().Be("conference.registrations");
        spec.Types.Should().Contain("conference.catalog.seat-released.v1").And.OnlyHaveUniqueItems();
        spec.Topics.Should().Contain("conference.catalog.events").And.OnlyHaveUniqueItems().And.NotContain(topic => !topic.EndsWith(".events", StringComparison.Ordinal));
    }

    // 06 §6, plan 0027 (Approach): a migrator host shares the service's module, handlers included, and does not consume.
    [Fact]
    public async Task MigratorHost_WithHandlers_DoesNotSubscribe()
    {
        using var host = await ConsumerHost.StartAsync(Ct, migrator: true).ConfigureAwait(true);

        var specs = host.Transport.Specs;

        specs.Should().BeEmpty();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;
}
