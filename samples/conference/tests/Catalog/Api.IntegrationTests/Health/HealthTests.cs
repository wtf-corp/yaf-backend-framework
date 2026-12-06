using System.Net;

namespace YAF.Samples.Conference.Catalog.Api.IntegrationTests.Health;

// The Catalog API's three health endpoints (12 §6; 08 §4): anonymous, each running the checks of its tag, with the default writer, which
// writes the status and no details. The test host cannot run Production, so the body test proves the writer, not the environment
// (plan 0020, T58).
[Trait("Category", "Docker")]
[Collection<CatalogApiHost>]
public sealed class HealthTests(CatalogApiHost app)
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Ready_DatabaseUp_Is200Async()
    {
        using var response = await GetAsync("/health/ready").ConfigureAwait(true);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Live_Is200Async()
    {
        using var response = await GetAsync("/health/live").ConfigureAwait(true);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Startup_MigrationsApplied_Is200Async()
    {
        using var response = await GetAsync("/health/startup").ConfigureAwait(true);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Ready_BodyIsTheStatusOnlyAsync()
    {
        using var response = await GetAsync("/health/ready").ConfigureAwait(true);

        (await response.Content.ReadAsStringAsync(_ct).ConfigureAwait(true)).Should().Be("Healthy");
    }

    // Calls the endpoint as an anonymous caller: no token, no tenant.
    private async Task<HttpResponseMessage> GetAsync(string route)
    {
        using var client = app.CreateClient();
        return await client.GetAsync(new Uri(route, UriKind.Relative), _ct).ConfigureAwait(true);
    }
}
