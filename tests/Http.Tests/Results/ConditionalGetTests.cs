using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application;
using YAF.Core.Results;
using YAF.Domain;
using YAF.Http;

namespace Http.Tests.Results;

// 08 §3 Concurrency (ETag, If-None-Match), 08 §6 (the cache header with an ETag). xUnit creates an instance per test, so each test has a
// host of its own.
public sealed class ConditionalGetTests : IAsyncLifetime
{
    private static readonly Guid s_version = Guid.Parse("0f8e4c1a-2b3d-4e5f-8a9b-0c1d2e3f4a5b");
    private static readonly string s_tag = $"\"{s_version:N}\"";

    private readonly HttpTestHost _host = new(Map, AddServices);

    [Fact]
    public async Task AVersionedValueOnGet_CarriesAStrongETag()
    {
        using var response = await SendAsync(HttpMethod.Get, "/versioned");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.ETag.Should().BeEquivalentTo(new { Tag = s_tag, IsWeak = false });
    }

    [Fact]
    public async Task IfNoneMatchWithTheTag_Is304WithoutABody()
    {
        using var response = await SendAsync(HttpMethod.Get, "/versioned", s_tag);

        response.StatusCode.Should().Be(HttpStatusCode.NotModified);
        response.Headers.ETag!.Tag.Should().Be(s_tag);
        (await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken)).Should().BeEmpty();
    }

    [Fact]
    public async Task IfNoneMatchStar_Is304()
    {
        using var response = await SendAsync(HttpMethod.Get, "/versioned", "*");

        response.StatusCode.Should().Be(HttpStatusCode.NotModified);
    }

    [Fact]
    public async Task IfNoneMatchWithTheTag_OnHead_Is304()
    {
        using var response = await SendAsync(HttpMethod.Head, "/versioned", s_tag);

        response.StatusCode.Should().Be(HttpStatusCode.NotModified);
        response.Headers.ETag!.Tag.Should().Be(s_tag);
    }

    // RFC 9110 §13.1.2: If-None-Match compares weakly, so W/ makes no difference.
    [Fact]
    public async Task IfNoneMatchWeakTagOfTheVersion_Is304()
    {
        using var response = await SendAsync(HttpMethod.Get, "/versioned", $"W/{s_tag}");

        response.StatusCode.Should().Be(HttpStatusCode.NotModified);
        response.Headers.ETag.Should().BeEquivalentTo(new { Tag = s_tag, IsWeak = false });
    }

    [Fact]
    public async Task IfNoneMatchListWithTheTag_Is304()
    {
        using var response = await SendAsync(HttpMethod.Get, "/versioned", $"\"{Guid.NewGuid():N}\", {s_tag}");

        response.StatusCode.Should().Be(HttpStatusCode.NotModified);
        response.Headers.ETag!.Tag.Should().Be(s_tag);
    }

    [Fact]
    public async Task IfNoneMatchListWithoutTheTag_Is200()
    {
        using var response = await SendAsync(HttpMethod.Get, "/versioned", $"\"{Guid.NewGuid():N}\", W/\"{Guid.NewGuid():N}\"");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.ETag!.Tag.Should().Be(s_tag);
    }

    [Fact]
    public async Task AnotherTag_Is200()
    {
        using var response = await SendAsync(HttpMethod.Get, "/versioned", $"\"{Guid.NewGuid():N}\"");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.ETag!.Tag.Should().Be(s_tag);
        (await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).Should().Contain("Keynote");
    }

    [Fact]
    public async Task APost_GetsNoETag()
    {
        using var response = await SendAsync(HttpMethod.Post, "/versioned", s_tag);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.ETag.Should().BeNull();
    }

    [Fact]
    public async Task AnUnversionedValue_GetsNoETag()
    {
        using var response = await SendAsync(HttpMethod.Get, "/unversioned", "*");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.ETag.Should().BeNull();
    }

    [Fact]
    public async Task TheCacheHeader_IsPrivateNoCache()
    {
        using var response = await SendAsync(HttpMethod.Get, "/versioned");

        // HttpClient parses the header and writes its directives in an order of its own.
        response.Headers.CacheControl.Should().BeEquivalentTo(new { Private = true, NoCache = true, NoStore = false });
    }

    public ValueTask InitializeAsync() => _host.StartAsync();

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string? ifNoneMatch = null)
    {
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
        if (ifNoneMatch is not null)
        {
            request.Headers.IfNoneMatch.ParseAdd(ifNoneMatch);
        }

        return await _host.Client.SendAsync(request, TestContext.Current.CancellationToken).ConfigureAwait(false);
    }

    // The request's execution context needs the application's accessor.
    private static void AddServices(IServiceCollection services) => services.AddYafApplication(static _ => { });

    private static Microsoft.AspNetCore.Http.IResult Versioned(HttpContext context) =>
        HttpResultMapper.ToResponse(Result.Success(new VersionedSession("Keynote", AggregateVersion.From(s_version))), context);

    // Anonymous: these tests check the conditional request, not authorization, which would refuse an endpoint that declares nothing (08 §2).
    private static void Map(WebApplication app)
    {
        var anonymous = app.MapGroup(string.Empty).AllowAnonymous();
        anonymous.MapMethods("/versioned", [HttpMethods.Get, HttpMethods.Head], Versioned);
        anonymous.MapPost("/versioned", Versioned);
        anonymous.MapGet("/unversioned", static (HttpContext context) => HttpResultMapper.ToResponse(Result.Success("Keynote"), context));
    }

    private sealed record VersionedSession(string Title, AggregateVersion Version) : IVersionedResponse;
}
