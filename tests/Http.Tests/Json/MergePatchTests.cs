using System.Net;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using YAF.Application;
using YAF.Core;

namespace Http.Tests.Json;

// 08 §3 Update: a PATCH body is JSON Merge Patch bound to Optional<T> members. A missing member is None, null is Some(null), a value is
// Some(value); a response writes a supplied optional's value and leaves an unsupplied one out. xUnit creates an instance per test, so each
// test has a host of its own.
public sealed class MergePatchTests : IAsyncLifetime
{
    private readonly HttpTestHost _host = new(Map, static services => services.AddYafApplication(static _ => { }));

    [Fact]
    public async Task AMissingMember_IsNone()
    {
        var bound = await PatchAsync("""{"title":"DDD"}""", "application/json");

        bound.Should().Be("title=Some(DDD) abstract=None capacity=None");
    }

    [Fact]
    public async Task Null_IsSomeNull()
    {
        var bound = await PatchAsync("""{"abstract":null}""", "application/json");

        bound.Should().Be("title=None abstract=Some(null) capacity=None");
    }

    [Fact]
    public async Task AValue_IsSome()
    {
        var bound = await PatchAsync("""{"title":"DDD","abstract":"Aggregates","capacity":40}""", "application/json");

        bound.Should().Be("title=Some(DDD) abstract=Some(Aggregates) capacity=Some(40)");
    }

    [Fact]
    public async Task MergePatchContentType_Binds()
    {
        var bound = await PatchAsync("""{"capacity":40}""", "application/merge-patch+json");

        bound.Should().Be("title=None abstract=None capacity=Some(40)");
    }

    [Fact]
    public async Task Writing_AnOptional_WritesItsValueOrNothing()
    {
        using var response = await _host.Client.GetAsync(new Uri("/session", UriKind.Relative), TestContext.Current.CancellationToken);

        (await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))
            .Should().Be("""{"title":"DDD","abstract":null}""");
    }

    public ValueTask InitializeAsync() => _host.StartAsync();

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    // Anonymous: these tests check the JSON options, not authorization, which would refuse an endpoint that declares nothing (08 §2).
    private static void Map(WebApplication app)
    {
        var anonymous = app.MapGroup(string.Empty).AllowAnonymous();
        anonymous.MapPatch("/session", static (ChangeSession change) => TypedResults.Text(
            $"title={Describe(change.Title)} abstract={Describe(change.Abstract)} capacity={Describe(change.Capacity)}"));
        anonymous.MapGet("/session", static () => TypedResults.Ok(new ChangeSession("DDD", (string?)null, default)));
    }

    private static string Describe<T>(Optional<T> optional) =>
        optional.HasValue ? $"Some({(optional.Value is null ? "null" : optional.Value)})" : "None";

    private async Task<string> PatchAsync(string json, string mediaType)
    {
        using var body = new StringContent(json, Encoding.UTF8, mediaType);
        using var response = await _host.Client.PatchAsync(new Uri("/session", UriKind.Relative), body, TestContext.Current.CancellationToken)
            .ConfigureAwait(false);
        var content = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken).ConfigureAwait(false);
        response.StatusCode.Should().Be(HttpStatusCode.OK, content);
        return content;
    }

    private sealed record ChangeSession(Optional<string> Title, Optional<string?> Abstract, Optional<int> Capacity);
}
