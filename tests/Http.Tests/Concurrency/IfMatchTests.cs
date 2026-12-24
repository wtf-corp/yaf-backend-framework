using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application;
using YAF.Application.Authorization;
using YAF.Application.Pipeline;
using YAF.Core.Results;
using YAF.Domain;
using YAF.Http;
using YAF.Http.Authorization;
using YAF.Http.Concurrency;

namespace Http.Tests.Concurrency;

// 08 §3 Concurrency (If-Match, Http:RequireIfMatch, [RequiresIfMatch]; Q2): IfMatch binds a quoted strong tag from the header, and an
// endpoint that dispatches a [RequiresIfMatch] request with PUT, PATCH or DELETE, or any such endpoint with Http:RequireIfMatch on, refuses
// a request without the header before binding. The requests are anonymous: these tests check the header, not authorization.
public sealed class IfMatchTests
{
    private const string Body = """{"title":"Keynote"}""";

    private static readonly Guid s_version = Guid.Parse("0f8e4c1a-2b3d-4e5f-8a9b-0c1d2e3f4a5b");
    private static readonly string s_tag = $"\"{s_version:N}\"";

    [Fact]
    public void TryParse_TakesAQuotedStrongTag()
    {
        IfMatch.TryParse(s_tag, out var ifMatch).Should().BeTrue();

        ifMatch.Version.Should().Be(AggregateVersion.From(s_version));
    }

    [Theory]
    [InlineData("W/\"0f8e4c1a2b3d4e5f8a9b0c1d2e3f4a5b\"")]
    [InlineData("0f8e4c1a2b3d4e5f8a9b0c1d2e3f4a5b")]
    [InlineData("\"not-a-version\"")]
    [InlineData("*")]
    [InlineData("")]
    [InlineData(null)]
    public void TryParse_RefusesAnythingElse(string? value)
    {
        IfMatch.TryParse(value, out _).Should().BeFalse();
    }

    [Fact]
    public async Task APutOfARequiresIfMatchRequestWithoutTheHeader_Is412IfMatchRequired()
    {
        var response = await SendAsync(requireIfMatch: false, HttpMethod.Put, "/sessions", ifMatch: null, Body);

        response.Should().Be((HttpStatusCode.PreconditionFailed, HttpErrors.IfMatchRequired.Code));
    }

    [Fact]
    public async Task AQuotedStrongTag_BindsFromTheHeader()
    {
        var response = await SendAsync(requireIfMatch: false, HttpMethod.Put, "/sessions", s_tag, Body);

        response.Should().Be((HttpStatusCode.OK, s_version.ToString()));
    }

    [Fact]
    public async Task AWeakTag_IsMalformed()
    {
        var response = await SendAsync(requireIfMatch: false, HttpMethod.Put, "/sessions", "W/" + s_tag, Body);

        response.Should().Be((HttpStatusCode.BadRequest, HttpErrors.MalformedRequest.Code));
    }

    [Fact]
    public async Task TheCheck_RunsBeforeBinding()
    {
        var response = await SendAsync(requireIfMatch: false, HttpMethod.Put, "/sessions", ifMatch: null, "{");

        response.Should().Be((HttpStatusCode.PreconditionFailed, HttpErrors.IfMatchRequired.Code));
    }

    [Theory]
    [InlineData("PUT")]
    [InlineData("PATCH")]
    [InlineData("DELETE")]
    public async Task RequireIfMatchOn_CoversEveryPutPatchAndDelete(string method)
    {
        var response = await SendAsync(requireIfMatch: true, new HttpMethod(method), "/unmarked", ifMatch: null);

        response.Should().Be((HttpStatusCode.PreconditionFailed, HttpErrors.IfMatchRequired.Code));
    }

    [Theory]
    [InlineData("PUT")]
    [InlineData("PATCH")]
    [InlineData("DELETE")]
    public async Task RequireIfMatchOff_LeavesAnUnmarkedRequestAlone(string method)
    {
        var response = await SendAsync(requireIfMatch: false, new HttpMethod(method), "/unmarked", ifMatch: null);

        response.Status.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task AGet_IsNeverChecked()
    {
        var response = await SendAsync(requireIfMatch: true, HttpMethod.Get, "/sessions", ifMatch: null);

        response.Status.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task AnEndpointThatDispatchesNothing_IsNeverChecked()
    {
        var response = await SendAsync(requireIfMatch: true, HttpMethod.Put, "/dispatches-nothing", ifMatch: null);

        response.Status.Should().Be(HttpStatusCode.OK);
    }

    // Starts a host of its own, sends one request and returns the status and the problem's code, or for a 200 the JSON string it holds.
    private static async Task<(HttpStatusCode Status, string? Code)> SendAsync(
        bool requireIfMatch, HttpMethod method, string path, string? ifMatch, string? body = null)
    {
        var host = new HttpTestHost(
            Map,
            static services => services.AddYafApplication(static _ => { }),
            builder => builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Http:RequireIfMatch"] = requireIfMatch ? "true" : "false",
            }));
        await using (host.ConfigureAwait(true))
        {
            await host.StartAsync().ConfigureAwait(true);
            using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
            if (ifMatch is not null)
            {
                request.Headers.TryAddWithoutValidation("If-Match", ifMatch).Should().BeTrue();
            }

            if (body is not null)
            {
                request.Content = new StringContent(body, Encoding.UTF8, "application/json");
            }

            using var response = await host.Client.SendAsync(request, TestContext.Current.CancellationToken).ConfigureAwait(true);
            var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken).ConfigureAwait(true);
            if (text.Length == 0)
            {
                return (response.StatusCode, null);
            }

            using var document = JsonDocument.Parse(text);
            var root = document.RootElement;
            return (response.StatusCode, root.ValueKind == JsonValueKind.Object ? root.GetProperty("code").GetString() : root.GetString());
        }
    }

    private static void Map(WebApplication app)
    {
        app.MapPut("/sessions", static ([FromHeader(Name = "If-Match")] IfMatch ifMatch, [FromBody] JsonElement body) => TypedResults.Ok(ifMatch.Version.Value))
            .Dispatches<RenameSessionCommand>();
        app.MapGet("/sessions", static () => TypedResults.Ok()).Dispatches<RenameSessionCommand>();
        app.MapMethods("/unmarked", ["PUT", "PATCH", "DELETE"], static () => TypedResults.Ok()).Dispatches<ArchiveSessionCommand>();
        app.MapPut("/dispatches-nothing", static () => TypedResults.Ok()).AllowAnonymous();
    }

    [RequiresIfMatch]
    [AllowAnonymousRequest]
    private abstract record RenameSessionCommand : ICommand<Result>;

    [AllowAnonymousRequest]
    private abstract record ArchiveSessionCommand : ICommand<Result>;
}
