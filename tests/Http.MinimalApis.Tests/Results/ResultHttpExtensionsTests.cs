using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using YAF.Core.Results;
using YAF.Http;
using YAF.Http.MinimalApis;

namespace Http.MinimalApis.Tests.Results;

public sealed class ResultHttpExtensionsTests : IDisposable
{
    private readonly IHost _host;

    public ResultHttpExtensionsTests()
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Configuration.AddInMemoryCollection([new("Http:ValidationStatusCode", "422")]);
        builder.AddYafHttp();
        _host = builder.Build();
    }

    [Fact]
    public async Task ToHttpResult_Success_IsOkWithTheValue()
    {
        var context = Request();

        var response = Result.Success(new SessionResponse(7, "Keynote")).ToHttpResult(context);
        await response.ExecuteAsync(context);

        response.Result.Should().BeOfType<Ok<SessionResponse>>().Which.Value.Should().Be(new SessionResponse(7, "Keynote"));
        context.Response.StatusCode.Should().Be(StatusCodes.Status200OK);
        Body(context).GetProperty("title").GetString().Should().Be("Keynote");
    }

    [Fact]
    public async Task ToHttpResult_Failure_IsTheMappersProblem()
    {
        var context = Request();
        Result<SessionResponse> failure = ResultErrors.TitleRequired.At("title");

        var response = failure.ToHttpResult(context);
        await response.ExecuteAsync(context);

        response.Result.Should().BeOfType<ProblemHttpResult>();
        context.Response.StatusCode.Should().Be(StatusCodes.Status422UnprocessableEntity);
        context.Response.ContentType.Should().StartWith("application/problem+json");
        Body(context).GetProperty("code").GetString().Should().Be(ResultErrors.TitleRequired.Code);
        Body(context).GetProperty("instance").GetString().Should().Be("/api/v1/sessions");
    }

    [Fact]
    public async Task ToCreatedHttpResult_SetsTheLocation()
    {
        var context = Request();

        var response = Result.Success(new SessionResponse(7, "Keynote")).ToCreatedHttpResult(Location, context);
        await response.ExecuteAsync(context);

        response.Result.Should().BeOfType<Created<SessionResponse>>();
        context.Response.StatusCode.Should().Be(StatusCodes.Status201Created);
        context.Response.Headers.Location.ToString().Should().Be("/api/v1/sessions/7");
        Body(context).GetProperty("id").GetInt32().Should().Be(7);
    }

    [Fact]
    public async Task ToAcceptedHttpResult_SetsTheLocation()
    {
        var context = Request();

        var response = Result.Success(new SessionResponse(7, "Keynote")).ToAcceptedHttpResult(Location, context);
        await response.ExecuteAsync(context);

        response.Result.Should().BeOfType<Accepted<SessionResponse>>();
        context.Response.StatusCode.Should().Be(StatusCodes.Status202Accepted);
        context.Response.Headers.Location.ToString().Should().Be("/api/v1/sessions/7");
        Body(context).GetProperty("id").GetInt32().Should().Be(7);
    }

    [Fact]
    public async Task ToNoContentHttpResult_Is204()
    {
        var context = Request();

        var response = Result.Success().ToNoContentHttpResult(context);
        await response.ExecuteAsync(context);

        response.Result.Should().BeOfType<NoContent>();
        context.Response.StatusCode.Should().Be(StatusCodes.Status204NoContent);
        context.Response.Body.Length.Should().Be(0);
    }

    public void Dispose() => _host.Dispose();

    private static Uri Location(SessionResponse session) => new($"/api/v1/sessions/{session.Id}", UriKind.Relative);

    private static JsonElement Body(HttpContext context)
    {
        context.Response.Body.Position = 0;
        using var document = JsonDocument.Parse(context.Response.Body);
        return document.RootElement.Clone();
    }

    private DefaultHttpContext Request()
    {
        var context = new DefaultHttpContext { RequestServices = _host.Services };
        context.Request.Path = "/api/v1/sessions";
        context.Response.Body = new MemoryStream();
        return context;
    }

    internal sealed record SessionResponse(int Id, string Title);
}
