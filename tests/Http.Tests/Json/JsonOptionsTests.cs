using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Http.Tests.Json;

// The in-process Kestrel host of T55 (HttpTestHost), not TestServer: the test host package is not a dependency of this project.
// xUnit creates an instance per test, so each test has a host of its own.
public sealed class JsonOptionsTests : IAsyncLifetime
{
    private static readonly SessionView s_session = new("Domain-driven design", SessionFormat.Workshop, SessionStatus.Published);

    private readonly HttpTestHost _host = new(Map, static _ => { });

    [Fact]
    public async Task SmartEnumeration_WritesItsCode()
    {
        var session = await GetSessionAsync();

        session.GetProperty("format").GetRawText().Should().Be("\"workshop\"");
    }

    [Fact]
    public async Task Enum_WritesAString()
    {
        var session = await GetSessionAsync();

        session.GetProperty("status").GetRawText().Should().Be("\"Published\"");
    }

    [Fact]
    public async Task Properties_AreCamelCase()
    {
        var session = await GetSessionAsync();

        session.EnumerateObject().Select(property => property.Name).Should().Equal("sessionTitle", "format", "status");
    }

    [Fact]
    public async Task SmartEnumeration_ReadsItsCode()
    {
        using var body = new StringContent("\"workshop\"", Encoding.UTF8, "application/json");

        using var response = await _host.Client.PostAsync(new Uri("/formats", UriKind.Relative), body, TestContext.Current.CancellationToken);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).Should().Be(SessionFormat.Workshop.Name);
    }

    public ValueTask InitializeAsync() => _host.StartAsync();

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    private static void Map(WebApplication app)
    {
        app.MapGet("/session", () => TypedResults.Ok(s_session));
        app.MapPost("/formats", (SessionFormat format) => TypedResults.Text(format.Name));
    }

    private async Task<JsonElement> GetSessionAsync() =>
        await _host.Client.GetFromJsonAsync<JsonElement>(new Uri("/session", UriKind.Relative), TestContext.Current.CancellationToken)
            .ConfigureAwait(false);
}
