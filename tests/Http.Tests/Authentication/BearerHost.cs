using System.Net;
using System.Net.Http.Headers;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application;
using HttpResult = Microsoft.AspNetCore.Http.IResult;

namespace Http.Tests.Authentication;

/// <summary>
/// A host whose authentication the caller sets up, with the bearer handler reading the keys of an <see cref="InProcessIssuer"/> through its
/// back channel. Its endpoint <c>/whoami</c> authenticates the request with the default scheme and answers 200 with the claim types of the
/// principal, or 401 with the type name of the validation failure, so that a test sees why a token was refused.
/// </summary>
internal sealed class BearerHost : IAsyncDisposable
{
    private readonly Action<WebApplicationBuilder> _authentication;
    private readonly HttpTestHost _host;

    /// <param name="authentication">Sets up the authentication of the host, with JWT bearer as its default scheme.</param>
    public BearerHost(Action<WebApplicationBuilder> authentication)
    {
        _authentication = authentication;
        _host = new HttpTestHost(Map, static services => services.AddYafApplication(static _ => { }), Configure);
    }

    public InProcessIssuer Issuer { get; } = new();

    public ValueTask StartAsync() => _host.StartAsync();

    /// <summary>Sends <paramref name="token"/> as the bearer token of a request to <c>/whoami</c>.</summary>
    public async Task<(HttpStatusCode Status, string Body)> SendAsync(string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri("/whoami", UriKind.Relative));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await _host.Client.SendAsync(request, TestContext.Current.CancellationToken).ConfigureAwait(false);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken).ConfigureAwait(false));
    }

    public async ValueTask DisposeAsync()
    {
        await _host.DisposeAsync().ConfigureAwait(false);
        Issuer.Dispose();
    }

    // Anonymous: this host tests authentication, not authorization, which would refuse an endpoint that declares nothing (08 §2).
    private static void Map(WebApplication app) => app.MapGet("/whoami", static async (HttpContext context) =>
    {
        var result = await context.AuthenticateAsync().ConfigureAwait(false);
        return result.Succeeded
            ? (HttpResult)TypedResults.Ok(result.Principal.Claims.Select(claim => claim.Type))
            : TypedResults.Text(result.Failure?.GetType().Name ?? "NoResult", statusCode: StatusCodes.Status401Unauthorized);
    }).AllowAnonymous();

    private void Configure(WebApplicationBuilder builder)
    {
        _authentication(builder);
        builder.Services.Configure<JwtBearerOptions>(
            JwtBearerDefaults.AuthenticationScheme, options => options.BackchannelHttpHandler = Issuer.MetadataHandler);
    }
}
