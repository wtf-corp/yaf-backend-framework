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

// 09 §1 S3, §3: API keys are off by default (Auth:ApiKey:Enabled). When they are on, the service needs the app's IApiKeyStore and a key
// ring, UseYafHttp refuses to start without either and names it, and the api-key-pepper ring is required at startup. Http.Tests does not
// reference YAF.Infrastructure, so the ring is a double that is registered and never used.
public sealed class ApiKeyOptionsTests
{
    [Fact]
    [Control("S3")]
    public void Enabled_DefaultsToFalse()
    {
        var options = new ApiKeyAuthOptions();

        options.Enabled.Should().BeFalse();
    }

    [Fact]
    [Control("S3")]
    public async Task Enabled_WithoutStore_FailsStartupNamingTheExtensionPoint()
    {
        await using var app = Build(enabled: true, store: false, keyRing: true);

        var use = () => app.UseYafHttp();

        use.Should().Throw<InvalidOperationException>().WithMessage($"*{nameof(IApiKeyStore)}*")
            .Which.Message.Should().NotContain(nameof(IKeyRing));
    }

    [Fact]
    [Control("S3")]
    public async Task Enabled_WithoutKeyRing_FailsStartup()
    {
        await using var app = Build(enabled: true, store: true, keyRing: false);

        var use = () => app.UseYafHttp();

        use.Should().Throw<InvalidOperationException>().WithMessage($"*{nameof(IKeyRing)}*")
            .Which.Message.Should().NotContain(nameof(IApiKeyStore));
    }

    [Fact]
    [Control("S3")]
    public async Task Disabled_NeedsNoStore()
    {
        await using var app = Build(enabled: false, store: false, keyRing: false);

        app.UseYafHttp();
        var start = () => app.StartAsync(TestContext.Current.CancellationToken);

        await start.Should().NotThrowAsync();
        app.Services.GetYafKeyPurposes().Should().NotContain(KeyPurposes.ApiKeyPepper);
        await app.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    [Control("S3")]
    public async Task Enabled_RequiresThePepperRing()
    {
        await using var app = Build(enabled: true, store: true, keyRing: true);

        var purposes = app.Services.GetYafKeyPurposes();

        purposes.Should().Contain(KeyPurposes.ApiKeyPepper);
    }

    // A service in Production with bearer authentication and a privilege source, on a loopback port the system picks.
    private static WebApplication Build(bool enabled, bool store, bool keyRing)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = Environments.Production });
        builder.WebHost.UseUrls("http://127.0.0.1:0")
            .UseSetting(WebHostDefaults.HttpPortsKey, string.Empty)
            .UseSetting(WebHostDefaults.HttpsPortsKey, string.Empty);
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Auth:Jwt:Authority"] = InProcessIssuer.Authority,
            ["Auth:Jwt:Audiences:0"] = InProcessIssuer.Audience,
            ["Auth:ApiKey:Enabled"] = enabled ? "true" : "false",
        });
        builder.AddYafHttp(static http => http.AddAuthentication());
        builder.Services.AddSingleton<IPrivilegeSource>(new NoGrants());
        if (store)
        {
            builder.Services.AddSingleton<IApiKeyStore>(new NoKeys());
        }

        if (keyRing)
        {
            builder.Services.AddScoped<IKeyRing>(static _ => new UnusedRing());
        }

        return builder.Build();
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
