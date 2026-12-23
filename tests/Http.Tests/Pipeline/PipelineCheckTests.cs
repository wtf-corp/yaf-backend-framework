using Http.Tests.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using YAF.Application.Authorization;
using YAF.Http;

namespace Http.Tests.Pipeline;

// 08 §1 and §7 item 6: only UseYafHttp builds the pipeline (Q5); the start fails when it is missing, called twice, or preceded by the
// platform's authentication or authorization, and the message names what is wrong.
public sealed class PipelineCheckTests
{
    [Fact]
    public async Task UseYafHttpOnce_Starts()
    {
        await using var app = Build();
        app.UseYafHttp();

        await app.StartAsync(TestContext.Current.CancellationToken);

        await app.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task AddYafHttpWithoutUseYafHttp_FailsTheStart()
    {
        await using var app = Build();

        var start = () => app.StartAsync(TestContext.Current.CancellationToken);

        (await start.Should().ThrowAsync<InvalidOperationException>()).WithMessage("*UseYafHttp was not called*");
    }

    [Fact]
    public async Task UseYafHttpTwice_FailsTheStart()
    {
        await using var app = Build();
        app.UseYafHttp();
        app.UseYafHttp();

        var start = () => app.StartAsync(TestContext.Current.CancellationToken);

        (await start.Should().ThrowAsync<InvalidOperationException>()).WithMessage("*UseYafHttp was called 2 times*");
    }

    [Fact]
    public async Task UseAuthenticationBeforeUseYafHttp_FailsTheStart()
    {
        await using var app = Build();
        app.UseAuthentication();
        app.UseYafHttp();

        var start = () => app.StartAsync(TestContext.Current.CancellationToken);

        (await start.Should().ThrowAsync<InvalidOperationException>()).WithMessage("*UseAuthentication was called before UseYafHttp*");
    }

    [Fact]
    public async Task UseAuthorizationBeforeUseYafHttp_FailsTheStart()
    {
        await using var app = Build();
        app.UseAuthorization();
        app.UseYafHttp();

        var start = () => app.StartAsync(TestContext.Current.CancellationToken);

        (await start.Should().ThrowAsync<InvalidOperationException>()).WithMessage("*UseAuthorization was called before UseYafHttp*");
    }

    [Fact]
    public async Task TheMessage_NamesWhatIsMissingOrMisordered()
    {
        await using var app = Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseYafHttp();

        var start = () => app.StartAsync(TestContext.Current.CancellationToken);

        var thrown = await start.Should().ThrowAsync<InvalidOperationException>();
        thrown.Which.Message.Should().Be(
            "The HTTP pipeline is not the one UseYafHttp builds (08 §1). "
            + "UseAuthentication was called before UseYafHttp: remove the call, UseYafHttp calls it at its place. "
            + "UseAuthorization was called before UseYafHttp: remove the call, UseYafHttp calls it at its place.");
    }

    // The settings UseYafHttp needs (09 §3): the in-process issuer's authority and audience, and a source that grants nothing.
    private static WebApplication Build()
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = Environments.Production });
        builder.WebHost.UseUrls("http://127.0.0.1:0")
            .UseSetting(WebHostDefaults.HttpPortsKey, string.Empty)
            .UseSetting(WebHostDefaults.HttpsPortsKey, string.Empty);
        builder.Logging.ClearProviders();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Auth:Jwt:Authority"] = InProcessIssuer.Authority,
            ["Auth:Jwt:Audiences:0"] = InProcessIssuer.Audience,
        });
        builder.AddYafHttp(static http => http.AddAuthentication());
        builder.Services.AddSingleton<IPrivilegeSource>(new NoGrants());
        return builder.Build();
    }
}
