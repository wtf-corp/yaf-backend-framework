using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using YAF.Application.Authorization;
using YAF.Application.Security.Protection;
using YAF.Http;
using YAF.Http.Authentication;
using YAF.Testing;

namespace Http.Tests.Authentication;

// 09 §1 S1, S3, §3: UseYafHttp refuses to set up a service that has no authentication or no IPrivilegeSource, and names what is missing,
// or whose authentication settings changed after AddAuthentication read them.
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

    // 08 §1, 09 §3: AddAuthentication chooses the schemes from the builder's configuration while Program.cs runs. A setting supplied
    // later would leave the schemes out of step with the options (a 500 for every bearer request), so the start fails naming the key.
    [Fact]
    [Control("S3")]
    public async Task AuthoritySetAfterAddAuthentication_FailsTheStartNamingIt()
    {
        await using var app = BuildWithLateSettings(
            before: new() { ["Auth:ApiKey:Enabled"] = "true" },
            after: new() { ["Auth:Jwt:Authority"] = InProcessIssuer.Authority, ["Auth:Jwt:Audiences:0"] = InProcessIssuer.Audience });

        var use = () => app.UseYafHttp();

        use.Should().Throw<InvalidOperationException>()
            .WithMessage("*Auth:Jwt:Authority*Set them in the builder's configuration before AddAuthentication*")
            .Which.Message.Should().NotContain("Auth:ApiKey:Enabled");
    }

    [Fact]
    [Control("S3")]
    public async Task ApiKeysTurnedOffAfterAddAuthentication_FailsTheStart()
    {
        await using var app = BuildWithLateSettings(
            before: new() { ["Auth:ApiKey:Enabled"] = "true" },
            after: new() { ["Auth:ApiKey:Enabled"] = "false" });

        var use = () => app.UseYafHttp();

        use.Should().Throw<InvalidOperationException>()
            .WithMessage("*Auth:ApiKey:Enabled*before AddAuthentication*")
            .Which.Message.Should().NotContain("Auth:Jwt:Authority");
    }

    [Fact]
    [Control("S3")]
    public async Task ApiKeysTurnedOnAfterAddAuthentication_FailsTheStart()
    {
        await using var app = BuildWithLateSettings(
            before: new() { ["Auth:ApiKey:Enabled"] = "false" },
            after: new() { ["Auth:ApiKey:Enabled"] = "true" });

        var use = () => app.UseYafHttp();

        use.Should().Throw<InvalidOperationException>()
            .WithMessage("*Auth:ApiKey:Enabled*before AddAuthentication*")
            .Which.Message.Should().NotContain("Auth:Jwt:Authority");
    }

    // Without providers, a trusted development issuer or API keys, Bearer is the one scheme and reads the authority when a request comes.
    [Fact]
    public async Task AuthoritySetAfterAddAuthentication_WithTheBearerSchemeAlone_Starts()
    {
        await using var app = BuildWithLateSettings(
            before: new() { ["Auth:ApiKey:Enabled"] = "false" },
            after: new() { ["Auth:Jwt:Authority"] = InProcessIssuer.Authority, ["Auth:Jwt:Audiences:0"] = InProcessIssuer.Audience });

        app.UseYafHttp();
        var start = () => app.StartAsync(TestContext.Current.CancellationToken);

        await start.Should().NotThrowAsync();
        await app.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task SettingsUnchanged_Starts()
    {
        await using var app = BuildWithLateSettings(
            before: new() { ["Auth:ApiKey:Enabled"] = "true" },
            after: new() { ["Auth:ApiKey:Enabled"] = "true", ["Http:ValidationStatusCode"] = "422" });

        app.UseYafHttp();
        var start = () => app.StartAsync(TestContext.Current.CancellationToken);

        await start.Should().NotThrowAsync();
        await app.StopAsync(TestContext.Current.CancellationToken);
    }

    // A service in Production on a loopback port the system picks, with the in-process issuer's settings when it adds authentication.
    private static WebApplication Build(bool authentication, bool privilegeSource)
    {
        var builder = NewBuilder();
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

    // A service with everything UseYafHttp requires, whose settings `before` are in its configuration when it adds authentication and
    // whose settings `after` are added to it afterwards, as ConfigureAppConfiguration of a test host does. Unless `after` holds the
    // authority, the in-process issuer's settings are there before.
    private static WebApplication BuildWithLateSettings(Dictionary<string, string?> before, Dictionary<string, string?> after)
    {
        var builder = NewBuilder();
        if (!after.ContainsKey("Auth:Jwt:Authority"))
        {
            before["Auth:Jwt:Authority"] = InProcessIssuer.Authority;
            before["Auth:Jwt:Audiences:0"] = InProcessIssuer.Audience;
        }

        builder.Configuration.AddInMemoryCollection(before);
        builder.AddYafHttp(static http => http.AddAuthentication());
        builder.Configuration.AddInMemoryCollection(after);
        builder.Services.AddSingleton<IPrivilegeSource>(new NoGrants())
            .AddSingleton<IApiKeyStore>(new NoKeys())
            .AddScoped<IKeyRing>(static _ => new UnusedRing());
        return builder.Build();
    }

    private static WebApplicationBuilder NewBuilder()
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = Environments.Production });
        builder.WebHost.UseUrls("http://127.0.0.1:0")
            .UseSetting(WebHostDefaults.HttpPortsKey, string.Empty)
            .UseSetting(WebHostDefaults.HttpsPortsKey, string.Empty);
        return builder;
    }

    private sealed class NoKeys : IApiKeyStore
    {
        public ValueTask<StoredApiKey?> FindAsync(string keyId, CancellationToken ct) => ValueTask.FromResult<StoredApiKey?>(null);
    }

    // Registered so that the ring is present; these tests never protect or hash.
    private sealed class UnusedRing : IKeyRing
    {
        public string CurrentKeyId(string purpose) => throw new NotSupportedException();

        public IReadOnlyList<string> KeyIds(string purpose) => throw new NotSupportedException();

        public string Protect(string purpose, ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> associatedData) => throw new NotSupportedException();

        public byte[] Unprotect(string purpose, string value, ReadOnlySpan<byte> associatedData) => throw new NotSupportedException();

        public byte[] Hmac(string purpose, string keyId, ReadOnlySpan<byte> data) => throw new NotSupportedException();
    }
}
