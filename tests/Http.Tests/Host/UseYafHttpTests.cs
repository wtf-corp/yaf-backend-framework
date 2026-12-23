using System.Net;
using Http.Tests.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application;
using YAF.Application.Authorization;
using YAF.Http;

namespace Http.Tests;

public sealed class UseYafHttpTests
{
    [Fact]
    public async Task UseYafHttp_ReturnsTheSameBuilder()
    {
        // UseYafHttp needs authentication and a privilege source (09 §3): the in-process issuer's settings and a source that grants nothing.
        var builder = WebApplication.CreateSlimBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Auth:Jwt:Authority"] = InProcessIssuer.Authority,
            ["Auth:Jwt:Audiences:0"] = InProcessIssuer.Audience,
        });
        builder.AddYafHttp(static http => http.AddAuthentication());
        builder.Services.AddSingleton<IPrivilegeSource>(new NoGrants());
        await using var app = builder.Build();

        var returned = app.UseYafHttp();

        returned.Should().BeSameAs(app);
    }

    [Fact]
    public async Task SecurityHeaders_ComeBeforeAuthentication()
    {
        // The endpoint declares nothing, so an anonymous caller is challenged by authorization; the headers enclose that step too.
        var host = new HttpTestHost(
            static app => app.MapGet("/declares-nothing", static () => "never"),
            static services => services.AddYafApplication(static _ => { }));
        await using (host.ConfigureAwait(true))
        {
            await host.StartAsync();

            using var response = await host.Client.GetAsync(
                new Uri("/declares-nothing", UriKind.Relative), TestContext.Current.CancellationToken);

            response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
            response.Headers.GetValues("Content-Security-Policy").Should().Equal("default-src 'none'; frame-ancestors 'none'");
            response.Headers.GetValues("Cache-Control").Should().Equal("no-store");
        }
    }
}
