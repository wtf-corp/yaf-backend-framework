using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application;

namespace Http.Tests.Json;

// The in-process Kestrel host of T55 (HttpTestHost), not TestServer: the test host package is not a dependency of this project.
// xUnit creates an instance per test, so each test has a host of its own.
public sealed class JsonOptionsTests : IAsyncLifetime
{
    private static readonly SessionView s_session = new("Domain-driven design", SessionFormat.Workshop, SessionStatus.Published);

    // The application's services: the execution context that UseYafHttp begins for each request needs them.
    private readonly HttpTestHost _host = new(Map, static services => services.AddYafApplication(static _ => { }));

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

    // ASP.NET Core's web defaults are camelCase already, so the host starts from options without a naming policy: the names are camelCase
    // only because AddYafHttp, which runs after configure, sets it (#603 item 32).
    [Fact]
    public async Task Properties_AreCamelCase()
    {
        var host = new HttpTestHost(
            Map,
            static services => services.AddYafApplication(static _ => { }),
            static builder => builder.Services.ConfigureHttpJsonOptions(static options => options.SerializerOptions.PropertyNamingPolicy = null));
        await using (host.ConfigureAwait(true))
        {
            await host.StartAsync();

            var session = await host.Client.GetFromJsonAsync<JsonElement>(new Uri("/session", UriKind.Relative), TestContext.Current.CancellationToken);

            session.EnumerateObject().Select(property => property.Name).Should().Equal("sessionTitle", "format", "status");
        }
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

    // Anonymous: these tests check the JSON options, not authorization, which would refuse an endpoint that declares nothing (08 §2).
    private static void Map(WebApplication app)
    {
        var anonymous = app.MapGroup(string.Empty).AllowAnonymous();
        anonymous.MapGet("/session", () => TypedResults.Ok(s_session));
        anonymous.MapPost("/formats", (SessionFormat format) => TypedResults.Text(format.Name));
    }

    private async Task<JsonElement> GetSessionAsync() =>
        await _host.Client.GetFromJsonAsync<JsonElement>(new Uri("/session", UriKind.Relative), TestContext.Current.CancellationToken)
            .ConfigureAwait(false);
}
