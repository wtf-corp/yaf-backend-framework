using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using YAF.Application.Authorization;
using YAF.Core.Results;
using YAF.Http;
using YAF.Http.MinimalApis;
using HttpResult = Microsoft.AspNetCore.Http.IResult;

namespace Http.MinimalApis.Tests.Results;

// 09 §3: a refused step-up tells the client to sign in again with a stronger method, as HttpResultMapper writes it, in every method.
public sealed class StepUpTests : IDisposable
{
    private readonly IHost _host;

    public StepUpTests()
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.AddYafHttp();
        _host = builder.Build();
    }

    public static TheoryData<string> Methods() =>
        [
            nameof(ResultHttpExtensions.ToHttpResult),
            nameof(ResultHttpExtensions.ToHttpResult) + "<T>",
            nameof(ResultHttpExtensions.ToCreatedHttpResult),
            nameof(ResultHttpExtensions.ToAcceptedHttpResult),
            nameof(ResultHttpExtensions.ToNoContentHttpResult),
        ];

    [Theory]
    [MemberData(nameof(Methods))]
    public async Task EachMethod_WritesTheInsufficientAuthenticationChallenge(string method)
    {
        var context = Request();
        Result failure = AuthorizationErrors.StepUpRequired;
        Result<string> valueFailure = AuthorizationErrors.StepUpRequired;

        HttpResult response = method switch
        {
            nameof(ResultHttpExtensions.ToHttpResult) => failure.ToHttpResult(context),
            nameof(ResultHttpExtensions.ToHttpResult) + "<T>" => valueFailure.ToHttpResult(context),
            nameof(ResultHttpExtensions.ToCreatedHttpResult) => valueFailure.ToCreatedHttpResult(Location, context),
            nameof(ResultHttpExtensions.ToAcceptedHttpResult) => valueFailure.ToAcceptedHttpResult(Location, context),
            _ => failure.ToNoContentHttpResult(context),
        };
        await response.ExecuteAsync(context);

        context.Response.StatusCode.Should().Be(StatusCodes.Status401Unauthorized);
        context.Response.Headers.WWWAuthenticate.ToString().Should().Be("Bearer error=\"insufficient_user_authentication\"");
    }

    public void Dispose() => _host.Dispose();

    private static Uri Location(string value) => new($"/api/v1/sessions/{value}", UriKind.Relative);

    private DefaultHttpContext Request()
    {
        var context = new DefaultHttpContext { RequestServices = _host.Services };
        context.Request.Path = "/api/v1/sessions";
        context.Response.Body = new MemoryStream();
        return context;
    }
}
