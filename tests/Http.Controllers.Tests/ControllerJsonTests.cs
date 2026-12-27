using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application;
using YAF.Core;
using YAF.Http.Concurrency;
using YAF.Http.Controllers;
using static Http.Controllers.Tests.SendTests;

namespace Http.Controllers.Tests;

// 08 §3: a controller reads request JSON with the settings of minimal APIs, strict reading and merge patch included.
public sealed class ControllerJsonTests : IAsyncLifetime
{
    private WebApplication _app = null!;
    private HttpClient _client = null!;

    [Fact]
    public async Task AnUnknownMember_IsMalformedAsInMinimalApis()
    {
        const string Body = """{"id":7,"title":"DDD","room":"A"}""";

        using var controller = await SendAsync(HttpMethod.Post, "/controller/sessions", Body);
        using var minimal = await SendAsync(HttpMethod.Post, "/minimal/sessions", Body);

        controller.StatusCode.Should().Be(HttpStatusCode.BadRequest).And.Be(minimal.StatusCode);
        controller.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        JsonElement.Parse(await BodyAsync(controller)).GetProperty("code").GetString().Should().Be("core.request.malformed")
            .And.Be(JsonElement.Parse(await BodyAsync(minimal)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task AMissingMember_BindsAsInMinimalApis()
    {
        const string Body = """{"id":7}""";

        using var controller = await SendAsync(HttpMethod.Post, "/controller/sessions", Body);
        using var minimal = await SendAsync(HttpMethod.Post, "/minimal/sessions", Body);

        controller.StatusCode.Should().Be(HttpStatusCode.OK).And.Be(minimal.StatusCode);
        (await BodyAsync(controller)).Should().Be(await BodyAsync(minimal));
    }

    [Theory]
    [InlineData("{}", "none")]
    [InlineData("""{"title":null}""", "null")]
    [InlineData("""{"title":"DDD"}""", "DDD")]
    public async Task AMergePatch_BindsTheOptionalMember(string body, string expected)
    {
        using var response = await SendAsync(HttpMethod.Patch, "/controller/sessions", body, "application/merge-patch+json");

        (await BodyAsync(response)).Should().Be(expected);
    }

    [Fact]
    public async Task IfMatch_BindsFromTheHeader()
    {
        const string Version = "0193a4b56c7d7e8f9a0b1c2d3e4f5a03";
        using var request = new HttpRequestMessage(HttpMethod.Put, new Uri("/controller/sessions", UriKind.Relative));
        request.Headers.TryAddWithoutValidation("If-Match", $"\"{Version}\"");

        using var response = await _client.SendAsync(request, TestContext.Current.CancellationToken);

        (await BodyAsync(response)).Should().Be(Version);
    }

    [Fact]
    public void AddYafControllers_IsIdempotent()
    {
        var services = new ServiceCollection();
        services.AddYafControllers();
        var count = services.Count;

        services.AddYafControllers();

        services.Should().HaveCount(count);
    }

    public async ValueTask InitializeAsync() =>
        (_app, _client) = await StartAsync(MapMinimal, static dispatcher => new DraftsController(dispatcher)).ConfigureAwait(false);

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _app.DisposeAsync().ConfigureAwait(false);
    }

    private static void MapMinimal(WebApplication app) =>
        app.MapPost("/minimal/sessions", static (SessionView session) => TypedResults.Ok(session)).AllowAnonymous();

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string json, string mediaType = "application/json")
    {
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
        request.Content = new StringContent(json, Encoding.UTF8, mediaType);
        return await _client.SendAsync(request, TestContext.Current.CancellationToken).ConfigureAwait(false);
    }

    private sealed record SessionPatch(Optional<string?> Title);

    [Route("controller")]
    private sealed class DraftsController(IDispatcher dispatcher) : YafControllerBase(dispatcher)
    {
        [HttpPost("sessions")]
        public OkObjectResult Create(SessionView session) => Ok(session);

        [HttpPatch("sessions")]
        public ContentResult Patch(SessionPatch patch) =>
            Content(patch == new SessionPatch(default) ? "none" : patch.Title.Value ?? "null", "text/plain");

        // MVC binds IfMatch from the header through its TryParse, as minimal APIs do (research §3).
        [HttpPut("sessions")]
        public ContentResult Put([FromHeader(Name = "If-Match")] IfMatch ifMatch) => Content(ifMatch.Version.Value.ToString("N"), "text/plain");
    }
}
