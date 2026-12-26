using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Hosting;
using YAF.Application;
using YAF.Core.Results;
using YAF.Domain;
using YAF.Http;
using YAF.Http.MinimalApis;

namespace Http.MinimalApis.Tests.Results;

// 08 §3 Concurrency (ETag, If-None-Match) and 08 §2 (both styles answer alike), through the minimal API helper.
public sealed class ConditionalGetTests : IDisposable
{
    private static readonly Guid s_version = Guid.Parse("0f8e4c1a-2b3d-4e5f-8a9b-0c1d2e3f4a5b");
    private static readonly string s_tag = $"\"{s_version:N}\"";

    private readonly IHost _host;

    public ConditionalGetTests()
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.AddYafHttp();
        _host = builder.Build();
    }

    [Fact]
    public async Task AVersionedValueOnGet_CarriesAStrongETag()
    {
        var context = Request(HttpMethods.Get);

        var response = Versioned().ToHttpResult(context);
        await response.ExecuteAsync(context);

        context.Response.StatusCode.Should().Be(StatusCodes.Status200OK);
        context.Response.Headers.ETag.ToString().Should().Be(s_tag);
    }

    // MapYafGet maps GET only, so a HEAD reaches the helper only on a route mapped for it: a unit case on the context.
    [Fact]
    public async Task AVersionedValueOnHead_CarriesTheETag()
    {
        var context = Request(HttpMethods.Head);

        var response = Versioned().ToHttpResult(context);
        await response.ExecuteAsync(context);

        context.Response.StatusCode.Should().Be(StatusCodes.Status200OK);
        context.Response.Headers.ETag.ToString().Should().Be(s_tag);
    }

    [Fact]
    public async Task IfNoneMatchWithTheTag_Is304WithoutABody()
    {
        var context = Request(HttpMethods.Get, s_tag);

        var response = Versioned().ToHttpResult(context);
        await response.ExecuteAsync(context);

        response.Result.Should().BeOfType<StatusCodeHttpResult>().Which.StatusCode.Should().Be(StatusCodes.Status304NotModified);
        context.Response.StatusCode.Should().Be(StatusCodes.Status304NotModified);
        context.Response.Headers.ETag.ToString().Should().Be(s_tag);
        context.Response.Body.Length.Should().Be(0);
    }

    [Fact]
    public async Task IfNoneMatchWithAWeakTag_Is304()
    {
        var context = Request(HttpMethods.Get, $"W/{s_tag}");

        var response = Versioned().ToHttpResult(context);
        await response.ExecuteAsync(context);

        context.Response.StatusCode.Should().Be(StatusCodes.Status304NotModified);
    }

    [Fact]
    public async Task IfNoneMatchWithAListHoldingTheTag_Is304()
    {
        var context = Request(HttpMethods.Get, $"\"{Guid.NewGuid():N}\", {s_tag}");

        var response = Versioned().ToHttpResult(context);
        await response.ExecuteAsync(context);

        context.Response.StatusCode.Should().Be(StatusCodes.Status304NotModified);
    }

    [Fact]
    public async Task IfNoneMatchStar_Is304()
    {
        var context = Request(HttpMethods.Get, "*");

        var response = Versioned().ToHttpResult(context);
        await response.ExecuteAsync(context);

        context.Response.StatusCode.Should().Be(StatusCodes.Status304NotModified);
    }

    [Fact]
    public async Task AnotherTag_Is200WithTheValue()
    {
        var context = Request(HttpMethods.Get, $"\"{Guid.NewGuid():N}\"");

        var response = Versioned().ToHttpResult(context);
        await response.ExecuteAsync(context);

        response.Result.Should().BeOfType<Ok<VersionedSession>>();
        context.Response.StatusCode.Should().Be(StatusCodes.Status200OK);
        context.Response.Headers.ETag.ToString().Should().Be(s_tag);
        Body(context).GetProperty("title").GetString().Should().Be("Keynote");
    }

    [Fact]
    public async Task AnUnversionedValue_GetsNoETag()
    {
        var context = Request(HttpMethods.Get, "*");

        var response = Result.Success("Keynote").ToHttpResult(context);
        await response.ExecuteAsync(context);

        context.Response.StatusCode.Should().Be(StatusCodes.Status200OK);
        context.Response.Headers.ETag.Should().BeEmpty();
    }

    [Fact]
    public async Task APost_GetsNoETag()
    {
        var context = Request(HttpMethods.Post, s_tag);

        var response = Versioned().ToHttpResult(context);
        await response.ExecuteAsync(context);

        context.Response.StatusCode.Should().Be(StatusCodes.Status200OK);
        context.Response.Headers.ETag.Should().BeEmpty();
    }

    public void Dispose() => _host.Dispose();

    private static Result<VersionedSession> Versioned() => Result.Success(new VersionedSession("Keynote", AggregateVersion.From(s_version)));

    private static JsonElement Body(HttpContext context)
    {
        context.Response.Body.Position = 0;
        using var document = JsonDocument.Parse(context.Response.Body);
        return document.RootElement.Clone();
    }

    private DefaultHttpContext Request(string method, string? ifNoneMatch = null)
    {
        var context = new DefaultHttpContext { RequestServices = _host.Services };
        context.Request.Method = method;
        context.Request.Path = "/api/v1/sessions/7";
        if (ifNoneMatch is not null)
        {
            context.Request.Headers.IfNoneMatch = ifNoneMatch;
        }

        context.Response.Body = new MemoryStream();
        return context;
    }

    internal sealed record VersionedSession(string Title, AggregateVersion Version) : IVersionedResponse;
}
