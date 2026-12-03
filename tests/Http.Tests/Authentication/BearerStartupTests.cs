using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using YAF.Http;
using YAF.Testing;

namespace Http.Tests.Authentication;

// 09 §1 S3, §3: unsafe bearer settings stop the host before it listens, each problem named by its key and all of them reported together.
// The host runs in Production unless a test says otherwise; xUnit disposes it with the test's instance.
public sealed class BearerStartupTests : IAsyncDisposable
{
    // The issuer's own address over HTTP; the back channel serves its metadata whatever the scheme.
    private const string HttpAuthority = "http://issuer.example.test/";

    private BearerHost? _host;

    public ValueTask DisposeAsync() => _host?.DisposeAsync() ?? ValueTask.CompletedTask;

    [Fact]
    [Control("S3")]
    public async Task NoAuthority_FailsStartup()
    {
        var host = NewHost(builder => AddYafAuthentication(builder, new() { ["Auth:Jwt:Authority"] = null }));

        var start = () => host.StartAsync().AsTask();

        (await start.Should().ThrowAsync<OptionsValidationException>()).Which.Failures.Should().ContainSingle()
            .Which.Should().StartWith("Auth:Jwt:Authority ");
    }

    [Fact]
    [Control("S3")]
    public async Task NoAudience_FailsStartup()
    {
        var host = NewHost(builder => AddYafAuthentication(builder, new() { ["Auth:Jwt:Audiences:0"] = null }));

        var start = () => host.StartAsync().AsTask();

        (await start.Should().ThrowAsync<OptionsValidationException>()).Which.Failures.Should().ContainSingle()
            .Which.Should().StartWith("Auth:Jwt:Audiences ");
    }

    [Fact]
    [Control("S3")]
    public async Task HttpAuthority_OutsideDevelopment_FailsStartup()
    {
        var host = NewHost(builder => AddYafAuthentication(builder, new() { ["Auth:Jwt:Authority"] = HttpAuthority }));

        var start = () => host.StartAsync().AsTask();

        (await start.Should().ThrowAsync<OptionsValidationException>()).Which.Failures.Should().ContainSingle()
            .Which.Should().StartWith("Auth:Jwt:Authority ").And.Contain("HTTPS");
    }

    [Fact]
    public async Task HttpAuthority_InDevelopment_Starts()
    {
        var host = NewHost(builder =>
        {
            // The builder's environment is fixed to Production by the test host and is not the instance the services receive.
            builder.Environment.EnvironmentName = Environments.Development;
            builder.Services.AddSingleton<IHostEnvironment>(builder.Environment);
            AddYafAuthentication(builder, new() { ["Auth:Jwt:Authority"] = HttpAuthority });
        });
        await host.StartAsync();

        var (status, _) = await host.SendAsync(host.Issuer.CreateToken());

        status.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    [Control("S3")]
    public async Task SymmetricAlgorithmConfigured_FailsStartup()
    {
        var host = NewHost(builder => AddYafAuthentication(builder, new() { ["Auth:Jwt:Algorithms:0"] = "HS256" }));

        var start = () => host.StartAsync().AsTask();

        (await start.Should().ThrowAsync<OptionsValidationException>()).Which.Failures.Should().ContainSingle()
            .Which.Should().StartWith("Auth:Jwt:Algorithms ").And.Contain("HS256");
    }

    [Fact]
    [Control("S3")]
    public async Task Message_NamesTheKey()
    {
        var host = NewHost(builder => AddYafAuthentication(builder, new()
        {
            ["Auth:Jwt:Authority"] = HttpAuthority,
            ["Auth:Jwt:Audiences:0"] = null,
            ["Auth:Jwt:Algorithms:0"] = "none",
        }));

        var start = () => host.StartAsync().AsTask();

        (await start.Should().ThrowAsync<OptionsValidationException>()).WithMessage("*Auth:Jwt:Authority*Auth:Jwt:Audiences*Auth:Jwt:Algorithms*");
    }

    private BearerHost NewHost(Action<WebApplicationBuilder> authentication) => _host = new BearerHost(authentication);

    // The settings of a host that starts, with the keys in `change` replaced; a null value leaves the key out.
    private static void AddYafAuthentication(WebApplicationBuilder builder, Dictionary<string, string?> change)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Auth:Jwt:Authority"] = InProcessIssuer.Authority,
            ["Auth:Jwt:Audiences:0"] = InProcessIssuer.Audience,
        };
        foreach (var (key, value) in change)
        {
            settings[key] = value;
        }

        builder.Configuration.AddInMemoryCollection(settings.Where(setting => setting.Value is not null));
        builder.AddYafHttp(http => http.AddAuthentication());
    }
}
