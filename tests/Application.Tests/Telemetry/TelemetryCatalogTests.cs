using Application.Tests.Pipeline;
using YAF.Application.Pipeline;
using YAF.Application.Telemetry;
using YAF.Testing;

namespace Application.Tests.Telemetry;

// 12 §4, §5; ADR-0016 rule 9; plan 0020, T11.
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
