using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using YAF.Application.Authorization;
using YAF.Http;
using YAF.Testing;

namespace Http.Tests.Authentication;

// 09 §1 S1, S3, §3: UseYafHttp refuses to set up a service that has no authentication or no IPrivilegeSource, and names what is missing.
public sealed class StartupTests
{
    [Fact]
    [Control("S1")]
    [Control("S3")]
    public async Task UseYafHttp_WithoutAuthentication_DoesNotStart()
    {
        await using var app = Build(authentication: false, privilegeSource: true);

        var use = () => app.UseYafHttp();

        use.Should().Throw<InvalidOperationException>().WithMessage("*AddAuthentication()*")
            .Which.Message.Should().NotContain(nameof(IPrivilegeSource));
    }

    [Fact]
    [Control("S1")]
    [Control("S3")]
    public async Task UseYafHttp_WithoutAPrivilegeSource_DoesNotStartAndNamesIt()
    {
        await using var app = Build(authentication: true, privilegeSource: false);

        var use = () => app.UseYafHttp();

        use.Should().Throw<InvalidOperationException>().WithMessage($"*{nameof(IPrivilegeSource)}*")
            .Which.Message.Should().NotContain("AddAuthentication()");
    }

    [Fact]
    [Control("S3")]
    public async Task UseYafHttp_WithNeither_NamesBoth()
    {
        await using var app = Build(authentication: false, privilegeSource: false);

        var use = () => app.UseYafHttp();

        use.Should().Throw<InvalidOperationException>().WithMessage($"*AddAuthentication()*{nameof(IPrivilegeSource)}*");
    }

    [Fact]
    public async Task UseYafHttp_WithBoth_Starts()
    {
        await using var app = Build(authentication: true, privilegeSource: true);

        app.UseYafHttp();
        var start = () => app.StartAsync(TestContext.Current.CancellationToken);

        await start.Should().NotThrowAsync();
        await app.StopAsync(TestContext.Current.CancellationToken);
    }

    // A service in Production on a loopback port the system picks, with the in-process issuer's settings when it adds authentication.
    private static WebApplication Build(bool authentication, bool privilegeSource)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = Environments.Production });
        builder.WebHost.UseUrls("http://127.0.0.1:0")
            .UseSetting(WebHostDefaults.HttpPortsKey, string.Empty)
            .UseSetting(WebHostDefaults.HttpsPortsKey, string.Empty);
        if (authentication)
        {
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Auth:Jwt:Authority"] = InProcessIssuer.Authority,
                ["Auth:Jwt:Audiences:0"] = InProcessIssuer.Audience,
            });
            builder.AddYafHttp(static http => http.AddAuthentication());
        }
        else
        {
            builder.AddYafHttp();
        }

        if (privilegeSource)
        {
            builder.Services.AddSingleton<IPrivilegeSource>(new NoGrants());
        }

        return builder.Build();
    }
}
