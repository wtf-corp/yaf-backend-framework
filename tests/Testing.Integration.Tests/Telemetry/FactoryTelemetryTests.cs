using IntegrationTestApp;
using YAF.Testing.Integration;

namespace Testing.Integration.Tests.Telemetry;

// One anonymous request to the test app's /status, which dispatches GetStatusQuery through the default pipeline: its telemetry step logs
// Handled (event 1002, Debug), starts span yaf.request of source YAF.Application and records yaf.request.duration (15 §3.2).
public sealed class FactoryTelemetryTests
{
    [Fact]
    [Trait("Category", "Docker")]
    public async Task Request_IsInLogsSpansAndMetrics()
    {
        using var factory = await StartAsync().ConfigureAwait(true);

        await GetStatusAsync(factory).ConfigureAwait(true);

        factory.Logs.GetSnapshot().Should().Contain(record => record.Id.Id == 1002);
        factory.Spans.Should().Contain(span => span.OperationName == "yaf.request");
        factory.Metrics.GetMeasurements<double>("yaf.request.duration").Should().NotBeEmpty();
    }

    [Fact]
    [Trait("Category", "Docker")]
    public async Task Spans_OnlyYafSources()
    {
        using var factory = await StartAsync().ConfigureAwait(true);

        await GetStatusAsync(factory).ConfigureAwait(true);

        factory.Spans.Should().NotBeEmpty().And.OnlyContain(span => span.Source.Name.StartsWith("YAF.", StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Category", "Docker")]
    public async Task Metrics_RequestDuration_IsRecorded()
    {
        using var factory = await StartAsync().ConfigureAwait(true);

        await GetStatusAsync(factory).ConfigureAwait(true);

        factory.Metrics.GetMeasurements<double>("yaf.request.duration").Should().ContainSingle()
            .Which.Tags.Should().Contain("yaf.request.name", "GetStatusQuery").And.Contain("yaf.request.outcome", "success");
    }

    [Fact]
    [Trait("Category", "Docker")]
    public async Task TwoFactories_DoNotShareSpans()
    {
        using var first = await StartAsync().ConfigureAwait(true);
        using var second = await StartAsync().ConfigureAwait(true);

        await GetStatusAsync(first).ConfigureAwait(true);

        first.Spans.Should().Contain(span => span.OperationName == "yaf.request");
        second.Spans.Should().BeEmpty();
    }

    private static async Task GetStatusAsync(YafWebApplicationFactory<Program, TestAppContext> factory)
    {
        using var client = factory.CreateClient();
        using var response = await client.GetAsync(new Uri("/status", UriKind.Relative), TestContext.Current.CancellationToken)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
    }

    private static async Task<YafWebApplicationFactory<Program, TestAppContext>> StartAsync()
    {
        var factory = new YafWebApplicationFactory<Program, TestAppContext>("app");
        await factory.InitializeAsync().ConfigureAwait(true);
        return factory;
    }
}
