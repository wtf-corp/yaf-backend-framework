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

    [Fact]
    [Control("S3")]
    public async Task Provider_WithoutAuthority_FailsStartup()
    {
        var host = NewHost(builder => AddYafAuthentication(builder, WithoutTopLevel(new() { ["Auth:Jwt:Providers:p:Audiences:0"] = InProcessIssuer.Audience })));

        var start = () => host.StartAsync().AsTask();

        (await start.Should().ThrowAsync<OptionsValidationException>()).Which.Failures.Should().ContainSingle()
            .Which.Should().StartWith("Auth:Jwt:Providers:p:Authority ");
    }

    [Fact]
    [Control("S3")]
    public async Task Provider_WithoutAudience_FailsStartup()
    {
        var host = NewHost(builder => AddYafAuthentication(builder, WithoutTopLevel(new() { ["Auth:Jwt:Providers:p:Authority"] = InProcessIssuer.Authority })));

        var start = () => host.StartAsync().AsTask();

        (await start.Should().ThrowAsync<OptionsValidationException>()).Which.Failures.Should().ContainSingle()
            .Which.Should().StartWith("Auth:Jwt:Providers:p:Audiences ");
    }

    [Fact]
    [Control("S3")]
    public async Task Provider_HttpAuthority_OutsideDevelopment_FailsStartup()
    {
        var host = NewHost(builder => AddYafAuthentication(builder, WithoutTopLevel(Provider(HttpAuthority))));

        var start = () => host.StartAsync().AsTask();

        (await start.Should().ThrowAsync<OptionsValidationException>()).Which.Failures.Should().ContainSingle()
            .Which.Should().StartWith("Auth:Jwt:Providers:p:Authority ").And.Contain("HTTPS");
    }

    [Fact]
    public async Task ProvidersWithoutTopLevelAuthority_Start()
    {
        var host = NewHost(builder => AddYafAuthentication(builder, WithoutTopLevel(Provider(InProcessIssuer.Authority))));

        var start = () => host.StartAsync().AsTask();

        await start.Should().NotThrowAsync();
    }

    [Fact]
    [Control("S3")]
    public async Task TopLevelAudienceWithoutAuthority_WithProviders_FailsStartup()
    {
        var settings = Provider("https://other.example.test/");
        settings["Auth:Jwt:Authority"] = null;
        var host = NewHost(builder => AddYafAuthentication(builder, settings));

        var start = () => host.StartAsync().AsTask();

        (await start.Should().ThrowAsync<OptionsValidationException>()).Which.Failures.Should().ContainSingle()
            .Which.Should().StartWith("Auth:Jwt:Authority ");
    }

    [Fact]
    [Control("S3")]
    public async Task TwoEntriesWithTheSameAuthority_FailStartup()
    {
        var host = NewHost(builder => AddYafAuthentication(builder, Provider(InProcessIssuer.Authority)));

        var start = () => host.StartAsync().AsTask();

        (await start.Should().ThrowAsync<OptionsValidationException>()).Which.Failures.Should().ContainSingle()
            .Which.Should().StartWith("Auth:Jwt:Providers:p:Authority ").And.Contain("Auth:Jwt:Authority");
    }

    // Two authorities are compared by Uri.AbsoluteUri with one trailing slash trimmed, ordinally (Q2 of plan 0019):
    // the scheme and host in any case and a default port are one authority, a path in another case is another.
    [Fact]
    [Control("S3")]
    public Task TwoEntriesWhoseAuthoritiesDifferByATrailingSlash_FailStartup() =>
        TwoEntries_FailStartup("https://issuer.example.test/realm/", "https://issuer.example.test/realm");

    [Fact]
    [Control("S3")]
    public Task TwoEntriesWhoseHostsDifferInCase_FailStartup() =>
        TwoEntries_FailStartup("https://issuer.example.test/", "https://ISSUER.Example.Test/");

    [Fact]
    [Control("S3")]
    public Task TwoEntriesWhoseSchemesDifferInCase_FailStartup() =>
        TwoEntries_FailStartup("https://issuer.example.test/", "HTTPS://issuer.example.test/");

    [Fact]
    [Control("S3")]
    public Task TwoEntriesWhereOneNamesTheDefaultPort_FailStartup() =>
        TwoEntries_FailStartup("https://issuer.example.test/", "https://issuer.example.test:443/");

    [Fact]
    public async Task TwoEntriesWhosePathsDifferInCase_Start()
    {
        var settings = Provider("https://issuer.example.test/Realm");
        settings["Auth:Jwt:Authority"] = "https://issuer.example.test/realm";
        var host = NewHost(builder => AddYafAuthentication(builder, settings));

        var start = () => host.StartAsync().AsTask();

        await start.Should().NotThrowAsync();
    }

    // 08 §3: the tenant resolution settings are validated with the bearer settings, and their failures are reported in one exception.
    [Fact]
    public async Task BearerAndTenantResolutionFailures_FailStartupTogether()
    {
        var host = NewHost(builder => AddYafAuthentication(builder, new() { ["Auth:Jwt:Authority"] = null, ["TenantResolution:Header"] = " " }));

        var start = () => host.StartAsync().AsTask();

        var failures = (await start.Should().ThrowAsync<OptionsValidationException>()).Which.Failures.ToList();
        failures.Should().HaveCount(2).And.Contain("TenantResolution:Header must not be empty.")
            .And.ContainSingle(failure => failure.StartsWith("Auth:Jwt:Authority ", StringComparison.Ordinal));
    }

    private async Task TwoEntries_FailStartup(string topLevel, string provider)
    {
        var settings = Provider(provider);
        settings["Auth:Jwt:Authority"] = topLevel;
        var host = NewHost(builder => AddYafAuthentication(builder, settings));

        var start = () => host.StartAsync().AsTask();

        (await start.Should().ThrowAsync<OptionsValidationException>().ConfigureAwait(false)).Which.Failures.Should().ContainSingle()
            .Which.Should().StartWith("Auth:Jwt:Providers:p:Authority ").And.Contain("Auth:Jwt:Authority");
    }

    // The settings of one provider, named p, with an audience.
    private static Dictionary<string, string?> Provider(string authority) => new()
    {
        ["Auth:Jwt:Providers:p:Authority"] = authority,
        ["Auth:Jwt:Providers:p:Audiences:0"] = InProcessIssuer.Audience,
    };

    // `change` with the top-level authority and audience left out.
    private static Dictionary<string, string?> WithoutTopLevel(Dictionary<string, string?> change)
    {
        change["Auth:Jwt:Authority"] = null;
        change["Auth:Jwt:Audiences:0"] = null;
        return change;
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
