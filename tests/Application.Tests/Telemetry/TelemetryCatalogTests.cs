using Application.Tests.Pipeline;
using YAF.Application.Pipeline;
using YAF.Application.Telemetry;
using YAF.Testing;

namespace Application.Tests.Telemetry;

// 12 §2 rule 2, §4, §5; ADR-0016 rule 9; plan 0020, T11; plan 0023, T7; plan 0027, T6; plan 0028, T4.
public sealed class TelemetryCatalogTests
{
    [Fact]
    public void Catalog_MatchesApproved()
    {
        var lines = string.Join('\n', TelemetryCatalog.All);

        Approvals.Verify(lines, "telemetry");
    }

    [Fact]
    public void Catalog_EventIdsAreUniqueAndInTheirPackageRange()
    {
        var events = TelemetryCatalog.All.Where(entry => entry.Kind == "log").ToList();

        events.Select(entry => entry.EventId).Should().OnlyHaveUniqueItems();
        events.Select(entry => entry.Name).Should().OnlyHaveUniqueItems();
        events.Should().AllSatisfy(entry => entry.EventId.Should().BeInRange(
            TelemetryCatalog.EventIdRanges[entry.Owner].First, TelemetryCatalog.EventIdRanges[entry.Owner].Last));
    }

    [Fact]
    public void Catalog_HasTheLogEventsOfM5()
    {
        var events = TelemetryCatalog.All.Where(entry => entry.Kind == "log").Select(entry => (entry.EventId, entry.Name));

        events.Should().Contain(
        [
            (1004, "Payload"),
            (1005, "StartupCheckFailed"),
            (1006, "OptionsReloadRejected"),
            (1007, "UnsafeOptionActive"),
            (2006, "RowLevelSecurityNotEnforced"),
            (5001, "RedactionKeyGenerated"),
            (5002, "ConfigurationFingerprint"),
            (5003, "EffectiveOptions"),
        ]);
    }

    [Fact]
    public void Catalog_HasTheTelemetryOfM6()
    {
        var lines = TelemetryCatalog.All.Select(entry => entry.ToString());

        lines.Should().Contain(
        [
            "span yaf.audit.seal",
            "metric yaf.crypto.operations counter -",
            "metric yaf.crypto.reencrypt.remaining gauge -",
            "metric yaf.audit.unsealed gauge -",
            "metric yaf.audit.seal.lag gauge s",
            "metric yaf.audit.chain.verified counter -",
            "metric yaf.audit.chain.broken counter -",
            "log 2007 SealerFailed",
            "log 2008 AuditChainHead",
            "log 2009 ReEncryptionRemaining",
            "log 2010 SecurityEventStoreFailed",
            "log 2011 PartitionCreated",
            "log 2012 PartitionDropped",
            "log 5004 EphemeralKeyGenerated",
        ]);
    }

    // Plan 0027, T6 ("Telemetry names added").
    [Fact]
    public void Catalog_HasTheTelemetryOfM7()
    {
        var lines = TelemetryCatalog.All.Select(entry => entry.ToString());

        lines.Should().Contain(
        [
            "source YAF.Infrastructure.Messaging",
            "span send",
            "span process",
            "metric yaf.outbox.pending gauge -",
            "metric yaf.outbox.lag gauge s",
            "metric yaf.outbox.published counter -",
            "metric yaf.outbox.failed counter -",
            "metric yaf.outbox.parked counter -",
            "metric yaf.inbox.duplicates counter -",
            "metric yaf.messaging.process.duration histogram s",
            "metric yaf.messaging.ignored counter -",
            "metric yaf.messaging.dead_lettered counter -",
            "log 5005 OutboxRelayStarted",
            "log 5006 OutboxPublishFailed",
            "log 5007 OutboxRowParked",
            "log 5008 OutboxRelayFailed",
            "log 5009 MessageIgnored",
            "log 5010 MessageDeadLettered",
            "log 5011 MessageHandlerFailed",
            "log 5012 TopologyChecked",
        ]);
    }

    // Plan 0028, T4 ("Telemetry names added").
    [Fact]
    public void Catalog_HasTheLogEventsOfPlan0028()
    {
        var events = TelemetryCatalog.All.Where(entry => entry.Kind == "log").Select(entry => (entry.EventId, entry.Name, entry.Owner));

        events.Should().Contain(
        [
            (2013, "OutboxWakeUpMode", TelemetryCatalog.PersistenceEfCoreSource),
            (2014, "OutboxListenerFailed", TelemetryCatalog.PersistenceEfCoreSource),
            (5013, "PublishedEventOffTopic", TelemetryCatalog.InfrastructureSource),
            (6001, "BrokerConnectionLost", "YAF.Messaging.RabbitMq"),
            (6002, "BrokerConnectionRecovered", "YAF.Messaging.RabbitMq"),
        ]);
    }

    [Fact]
    public void EventIdRanges_HasTheRabbitMqRange()
    {
        TelemetryCatalog.EventIdRanges.Should().Contain("YAF.Messaging.RabbitMq", (6001, 6999));
    }

    [Fact]
    public void Catalog_MessagingSignalsHaveTheirOwners()
    {
        var owners = TelemetryCatalog.All.Where(entry => entry.Kind is "span" or "metric" or "log")
            .ToDictionary(entry => entry.Name, entry => entry.Owner);

        (owners["send"], owners["process"]).Should().Be(
            (TelemetryCatalog.InfrastructureMessagingSource, TelemetryCatalog.InfrastructureMessagingSource));
        (owners["yaf.outbox.pending"], owners["yaf.messaging.process.duration"], owners["TopologyChecked"]).Should().Be(
            (TelemetryCatalog.InfrastructureSource, TelemetryCatalog.InfrastructureSource, TelemetryCatalog.InfrastructureSource));
    }

    [Fact]
    public void Sources_CarryVersionAndSchemaUrl()
    {
        using var meters = new TelemetryCapture();
        var version = typeof(TelemetryMiddleware).Assembly.GetName().Version!.ToString();

        using var meter = TelemetryMiddleware.CreateMeter(meters);

        var source = TelemetryMiddleware.Source;
        (source.Name, source.Version, source.TelemetrySchemaUrl).Should().Be(
            (TelemetryCatalog.ApplicationSource, version, TelemetryCatalog.SchemaUrl));
        (meter.Name, meter.Version, meter.TelemetrySchemaUrl).Should().Be(
            (TelemetryCatalog.ApplicationSource, version, TelemetryCatalog.SchemaUrl));
    }
}
