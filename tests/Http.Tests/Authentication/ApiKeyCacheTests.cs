using System.Security.Cryptography;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using YAF.Application;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Application.Security;
using YAF.Application.Security.Protection;
using YAF.Core.Ids;
using YAF.Http;
using YAF.Http.Authentication;

namespace Http.Tests.Authentication;

// 09 §3: a resolved API key is cached by key id for at most 60 s and never past its expiry, so a revoked key is refused once its entry
// expires. The secret is still checked on every request.
public sealed class ApiKeyCacheTests : IAsyncDisposable
{
    private static readonly UserId s_ownerId = UserId.From(Guid.Parse("0193a5a0-0000-7000-8000-000000000001"));

    private readonly FakeTimeProvider _time = new();
    private readonly PepperRing _ring = new();
    private readonly CountingStore _store = new();
    private HttpTestHost? _host;

    [Fact]
    public async Task SecondRequestWithin60s_DoesNotAskTheStore()
    {
        var key = Create(_time.GetUtcNow().AddDays(1));
        var host = await StartAsync();

        var first = await SchemeAsync(host, key);
        _time.Advance(TimeSpan.FromSeconds(59));
        var second = await SchemeAsync(host, key);

        (first, second).Should().Be((ApiKeyDefaults.Scheme, ApiKeyDefaults.Scheme));
        _store.Lookups.Should().Be(1);
    }

    [Fact]
    public async Task After60s_AsksTheStoreAgain()
    {
        var key = Create(_time.GetUtcNow().AddDays(1));
        var host = await StartAsync();

        await SchemeAsync(host, key);
        _time.Advance(TimeSpan.FromSeconds(60));
        var second = await SchemeAsync(host, key);

        second.Should().Be(ApiKeyDefaults.Scheme);
        _store.Lookups.Should().Be(2);
    }

    [Fact]
    public async Task KeyExpiringWithinTheWindow_IsNotServedPastExpiry()
    {
        var key = Create(_time.GetUtcNow().AddSeconds(30));
        var host = await StartAsync();

        var first = await SchemeAsync(host, key);
        _time.Advance(TimeSpan.FromSeconds(30));
        var second = await SchemeAsync(host, key);

        (first, second).Should().Be((ApiKeyDefaults.Scheme, "none"));
        _store.Lookups.Should().Be(2);
    }

    [Fact]
    public async Task RevokedKey_RefusedOnceTheEntryExpires()
    {
        var key = Create(_time.GetUtcNow().AddDays(1));
        var host = await StartAsync();

        await SchemeAsync(host, key);
        _store.Keys.Clear();
        _time.Advance(TimeSpan.FromSeconds(59));
        var withinTheWindow = await SchemeAsync(host, key);
        _time.Advance(TimeSpan.FromSeconds(1));
        var afterIt = await SchemeAsync(host, key);

        (withinTheWindow, afterIt).Should().Be((ApiKeyDefaults.Scheme, "none"));
    }

    [Fact]
    public async Task CachedKey_WrongSecret_IsRefused()
    {
        var key = Create(_time.GetUtcNow().AddDays(1));
        var wrong = key[..^4] + (key.EndsWith("AAAA", StringComparison.Ordinal) ? "BBBA" : "AAAA");
        var host = await StartAsync();

        await SchemeAsync(host, key);
        var refused = await SchemeAsync(host, wrong);

        refused.Should().Be("none");
        _store.Lookups.Should().Be(1);
    }

    public async ValueTask DisposeAsync()
    {
        if (_host is not null)
        {
            await _host.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static async Task<string> SchemeAsync(HttpTestHost host, string key)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri("/scheme", UriKind.Relative));
        request.Headers.Add("X-Api-Key", key);
        using var response = await host.Client.SendAsync(request, TestContext.Current.CancellationToken).ConfigureAwait(false);
        return await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken).ConfigureAwait(false);
    }

    private static void Map(WebApplication app) =>
        app.MapGet("/scheme", static async (HttpContext context) =>
            (await context.AuthenticateAsync().ConfigureAwait(false)).Ticket?.AuthenticationScheme ?? "none").AllowAnonymous();

    private string Create(DateTimeOffset expiresAt)
    {
        var created = new ApiKeys(_ring).Create(Principal.User(s_ownerId), expiresAt);
        _store.Keys[created.Stored.KeyId] = created.Stored;
        return created.Key;
    }

    private async Task<HttpTestHost> StartAsync()
    {
        _host = new HttpTestHost(Map, AddServices, builder =>
        {
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Auth:Jwt:Authority"] = InProcessIssuer.Authority,
                ["Auth:Jwt:Audiences:0"] = InProcessIssuer.Audience,
                ["Auth:ApiKey:Enabled"] = "true",
            });
            builder.AddYafHttp(static http => http.AddAuthentication());
        });
        await _host.StartAsync().ConfigureAwait(false);
        return _host;
    }

    private void AddServices(IServiceCollection services) => services
        .AddSingleton<TimeProvider>(_time)
        .AddSingleton<IPermissionEvaluator>(new GrantsNothing())
        .AddYafApplication(static _ => { })
        .AddSingleton<ISecurityEventRecorder>(new DiscardingRecorder())
        .AddSingleton<IApiKeyStore>(_store)
        .AddScoped<IKeyRing>(_ => _ring);

    private sealed class CountingStore : IApiKeyStore
    {
        public Dictionary<string, StoredApiKey> Keys { get; } = [];

        public int Lookups { get; private set; }

        public ValueTask<StoredApiKey?> FindAsync(string keyId, CancellationToken ct)
        {
            Lookups++;
            return ValueTask.FromResult(Keys.GetValueOrDefault(keyId));
        }
    }

    private sealed class GrantsNothing : IPermissionEvaluator
    {
        public ValueTask<bool> HoldsAsync(Principal principal, TenantId tenant, string feature, string permission, CancellationToken ct) =>
            ValueTask.FromResult(false);

        public ValueTask<bool> HasAnyAsync(Principal principal, TenantId tenant, CancellationToken ct) => ValueTask.FromResult(false);
    }

    private sealed class DiscardingRecorder : ISecurityEventRecorder
    {
        public void Record(SecurityEvent securityEvent)
        {
        }
    }

    // One generated pepper key; only Hmac and CurrentKeyId are used by API keys.
    private sealed class PepperRing : IKeyRing
    {
        private readonly byte[] _key = RandomNumberGenerator.GetBytes(32);

        public string CurrentKeyId(string purpose) => "p1";

        public IReadOnlyList<string> KeyIds(string purpose) => ["p1"];

        public string Protect(string purpose, ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> associatedData) => throw new NotSupportedException();

        public byte[] Unprotect(string purpose, string value, ReadOnlySpan<byte> associatedData) => throw new NotSupportedException();

        public byte[] Hmac(string purpose, string keyId, ReadOnlySpan<byte> data) =>
            keyId == "p1" ? HMACSHA256.HashData(_key, data) : throw new CryptographicException("Unknown key id.");
    }
}
