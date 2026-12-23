using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using YAF.Application;

namespace Http.Tests.Json;

// 08 §3: a request body with an unknown member, a duplicate property or a depth over 32 is malformed; responses are written as before.
// xUnit creates an instance per test, so each test has a host of its own.
public sealed class StrictJsonTests : IAsyncLifetime
{
    private static readonly SessionView s_session = new("Domain-driven design", SessionFormat.Workshop, SessionStatus.Published);

    private readonly HttpTestHost _host = new(Map, static services => services.AddYafApplication(static _ => { }));

    [Fact]
    public async Task AnUnknownMember_IsMalformed()
    {
        using var response = await PostAsync("/sessions", """{"sessionTitle":"DDD","format":"workshop","status":"Published","room":"A"}""");

        await ShouldBeMalformedAsync(response);
    }

    [Fact]
    public async Task ADuplicateProperty_IsMalformed()
    {
        using var response = await PostAsync(
            "/sessions", """{"sessionTitle":"DDD","sessionTitle":"CQRS","format":"workshop","status":"Published"}""");

        await ShouldBeMalformedAsync(response);
    }

    [Fact]
    public async Task Depth33_IsMalformed()
    {
        using var response = await PostAsync("/documents", new string('[', 33) + new string(']', 33));

        await ShouldBeMalformedAsync(response);
    }

    [Fact]
    public async Task Depth32_Binds()
    {
        using var response = await PostAsync("/documents", new string('[', 32) + new string(']', 32));

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task Responses_AreUnchanged()
    {
        using var response = await _host.Client.GetAsync(new Uri("/session", UriKind.Relative), TestContext.Current.CancellationToken);

        (await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))
            .Should().Be("""{"sessionTitle":"Domain-driven design","format":"workshop","status":"Published"}""");
    }

    public ValueTask InitializeAsync() => _host.StartAsync();

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    // Anonymous: these tests check the JSON options, not authorization, which would refuse an endpoint that declares nothing (08 §2).
    private static void Map(WebApplication app)
    {
        var anonymous = app.MapGroup(string.Empty).AllowAnonymous();
        anonymous.MapGet("/session", () => TypedResults.Ok(s_session));
        anonymous.MapPost("/sessions", (SessionView session) => TypedResults.Ok(session));
        anonymous.MapPost("/documents", (JsonElement document) => TypedResults.NoContent());
    }

    private static async Task ShouldBeMalformedAsync(HttpResponseMessage response)
    {
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken).ConfigureAwait(false);
        problem.GetProperty("code").GetString().Should().Be("core.request.malformed");
    }

    private async Task<HttpResponseMessage> PostAsync(string path, string json)
    {
        using var body = new StringContent(json, Encoding.UTF8, "application/json");
        return await _host.Client.PostAsync(new Uri(path, UriKind.Relative), body, TestContext.Current.CancellationToken).ConfigureAwait(false);
    }
}
