using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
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
using YAF.Http.Authorization;
using YAF.Testing;

namespace Http.Tests.Authentication;

// 09 §3: with Auth:ApiKey:Enabled, a request with X-Api-Key goes to the API key scheme and authenticates as the stored key's owner, a user or
// a service, with amr = api-key; its privileges are the owner's. Any other request goes to the bearer scheme as before. A malformed,
// unknown, wrong or expired key is a 401 without detail; 09 §8: it records authn.failed and logs the key id only, never the key.
public sealed class ApiKeyAuthenticationTests : IAsyncDisposable
{
    private static readonly TenantId s_tenant = TenantId.From(Guid.Parse("0193a5a0-0000-7000-8000-0000000000a1"));
    private static readonly UserId s_ownerId = UserId.From(Guid.Parse("0193a5a0-0000-7000-8000-000000000001"));
    private static readonly UserId s_otherId = UserId.From(Guid.Parse("0193a5a0-0000-7000-8000-000000000002"));

    private readonly FakeTimeProvider _time = new();
    private readonly InProcessIssuer _issuer = new();
    private readonly PepperRing _ring = new();
    private readonly Dictionary<string, StoredApiKey> _stored = [];
    private readonly List<SecurityEvent> _events = [];
    private IApiKeyStore? _store;
    private HttpTestHost? _host;

    [Fact]
    public async Task ValidKey_AuthenticatesAsOwnerWithAmrApiKey()
    {
        var key = Create(Principal.User(s_ownerId));
        var host = await StartAsync(enabled: true);

        var actor = await ActorAsync(host, key);

        (actor.GetProperty("kind").GetString(), actor.GetProperty("userId").GetString()).Should().Be(("User", s_ownerId.ToString()));
        actor.GetProperty("methods").EnumerateArray().Select(method => method.GetString()).Should().Equal("api-key");
    }

    [Fact]
    public async Task ServiceOwner_IsTheServiceWithAmrApiKey()
    {
        var key = Create(Principal.Service("billing"));
        var host = await StartAsync(enabled: true);

        var actor = await ActorAsync(host, key);

        (actor.GetProperty("kind").GetString(), actor.GetProperty("name").GetString()).Should().Be(("Service", "billing"));
        actor.GetProperty("methods").EnumerateArray().Select(method => method.GetString()).Should().Equal("api-key");
    }

    [Fact]
    public async Task ExpiredKey_Is401AndAuthnFailed()
    {
        var key = Create(Principal.User(s_ownerId), expiresAt: _time.GetUtcNow().AddMinutes(-1));
        var host = await StartAsync(enabled: true);

        using var response = await SendAsync(host, "/export", key);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        var recorded = _events.Should().ContainSingle().Subject;
        (recorded.Type, recorded.Severity, recorded.Outcome, recorded.Reason)
            .Should().Be((SecurityEventTypes.AuthnFailed, SecurityEventSeverity.Warning, SecurityEventOutcome.Failure, "Expired"));
    }

    [Fact]
    public async Task ExpiresExactlyNow_IsRefused()
    {
        var key = Create(Principal.User(s_ownerId), expiresAt: _time.GetUtcNow());
        var host = await StartAsync(enabled: true);

        using var response = await SendAsync(host, "/export", key);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        _events.Should().ContainSingle().Which.Reason.Should().Be("Expired");
    }

    [Fact]
    public async Task UnknownKey_Is401()
    {
        var key = new ApiKeys(_ring).Create(Principal.User(s_ownerId), _time.GetUtcNow().AddDays(1)).Key;
        var host = await StartAsync(enabled: true);

        using var response = await SendAsync(host, "/export", key);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        JsonElement.Parse(body).GetProperty("code").GetString().Should().Be(AuthorizationErrors.Unauthenticated.Code);
        body.Should().NotContain(key[4..36]);
        _events.Should().ContainSingle().Which.Reason.Should().Be("UnknownKey");
    }

    [Fact]
    public async Task StoreReturnsAnotherKeyId_IsRefused()
    {
        // Q4: a store that ignores the id it is asked for gives back a valid key of another id; the handler refuses it before verifying.
        var created = new ApiKeys(_ring).Create(Principal.User(s_ownerId), _time.GetUtcNow().AddDays(1));
        _store = new AnyIdStore(created.Stored);
        var otherId = created.Stored.KeyId[0] == 'a' ? 'b' + created.Stored.KeyId[1..] : 'a' + created.Stored.KeyId[1..];
        var presented = $"yaf_{otherId}_{created.Key[(4 + 32 + 1)..]}";
        var host = await StartAsync(enabled: true);

        using var response = await SendAsync(host, "/export", presented);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        var recorded = _events.Should().ContainSingle().Subject;
        (recorded.Type, recorded.Reason).Should().Be((SecurityEventTypes.AuthnFailed, "UnknownKey"));
    }

    [Fact]
    public async Task RefusalLog_HoldsTheKeyIdOnly()
    {
        var key = Create(Principal.User(s_ownerId));
        Assert.True(ApiKeys.TryParse(key, out var keyId, out var secret));
        var wrong = key[..^4] + (key.EndsWith("AAAA", StringComparison.Ordinal) ? "BBBA" : "AAAA");
        var host = await StartAsync(enabled: true);

        using var response = await SendAsync(host, "/export", wrong);
        await host.StopAsync();

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        var logged = host.Logs.Entries.Should().ContainSingle(entry => entry.EventId.Id == 3002).Subject;
        (logged.Category, logged.EventId.Name).Should().Be(("YAF.Http.Authentication.ApiKeyAuthenticationHandler", "AuthnFailed"));
        (logged["KeyId"], logged["Failure"]).Should().Be((keyId, "InvalidSecret"));
        logged.Values.Select(value => value.Key).Should().BeEquivalentTo("KeyId", "Failure", "{OriginalFormat}");
        var secretStart = secret[..8];
        logged.Values.Should().NotContain(value => (value.Value as string ?? string.Empty).Contains(secretStart, StringComparison.Ordinal));
    }

    [Fact]
    [Control("S6")]
    public async Task KeyNeverInAnyLogRecord()
    {
        var valid = Create(Principal.User(s_ownerId));
        var expired = Create(Principal.User(s_ownerId), expiresAt: _time.GetUtcNow().AddMinutes(-1));
        var unknown = new ApiKeys(_ring).Create(Principal.User(s_ownerId), _time.GetUtcNow().AddDays(1)).Key;
        var host = await StartAsync(enabled: true);

        foreach (var key in new[] { valid, expired, unknown, valid[..^1] })
        {
            using var response = await SendAsync(host, "/export", key);
        }

        await host.StopAsync();

        // 09 §3: a key is yaf_, 32 lower-case hexadecimal digits, _ and the secret, 43 base64url characters. The secret is taken by
        // position, since base64url can itself contain _.
        const int SecretStart = 4 + 32 + 1;
        const int SecretLength = 43;
        var keys = new[] { valid, expired, unknown };
        keys.Should().AllSatisfy(key => key.Should().MatchRegex("^yaf_[0-9a-f]{32}_[A-Za-z0-9_-]{43}$"));
        var secrets = keys.Select(key => key[SecretStart..]).ToList();
        secrets.Should().AllSatisfy(secret => secret.Length.Should().Be(SecretLength));
        var texts = host.Logs.Entries
            .SelectMany(entry => entry.Values.Select(value => value.Value?.ToString() ?? string.Empty).Append(entry.Exception?.ToString() ?? string.Empty))
            .ToList();
        texts.Should().NotContain(text => secrets.Any(secret => text.Contains(secret, StringComparison.Ordinal)));
        texts.Should().NotContain(text => text.Contains("yaf_", StringComparison.Ordinal));
    }

    [Fact]
    public async Task BearerRequest_StillGoesToTheBearerScheme()
    {
        var host = await StartAsync(enabled: true);

        using var response = await SendAsync(host, "/whoami", apiKey: null, _issuer.CreateToken());

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var actor = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        actor.GetProperty("kind").GetString().Should().Be("User");
        actor.GetProperty("methods").EnumerateArray().Select(method => method.GetString()).Should().NotContain("api-key");
    }

    [Fact]
    public async Task Disabled_HeaderIsIgnored()
    {
        var key = Create(Principal.User(s_ownerId));
        var host = await StartAsync(enabled: false);

        var actor = await ActorAsync(host, key);
        using var response = await SendAsync(host, "/export", key);

        actor.GetProperty("kind").GetString().Should().Be("Anonymous");
        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        _events.Should().BeEmpty();
    }

    [Fact]
    public async Task OwnersPrivileges_Apply()
    {
        var owners = Create(Principal.User(s_ownerId));
        var others = Create(Principal.User(s_otherId));
        var host = await StartAsync(enabled: true);

        using var granted = await SendAsync(host, "/export", owners);
        using var refused = await SendAsync(host, "/export", others);

        granted.StatusCode.Should().Be(HttpStatusCode.OK);
        refused.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task SingleBearerProvider_ApiKeyHeader_GoesToTheApiKeyScheme()
    {
        var key = Create(Principal.User(s_ownerId));
        var host = await StartAsync(enabled: true);

        using var response = await SendAsync(host, "/scheme", key);

        (await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)).Should().Be(ApiKeyDefaults.Scheme);
    }

    public async ValueTask DisposeAsync()
    {
        if (_host is not null)
        {
            await _host.DisposeAsync().ConfigureAwait(false);
        }

        _issuer.Dispose();
    }

    private static async Task<JsonElement> ActorAsync(HttpTestHost host, string key)
    {
        using var response = await SendAsync(host, "/whoami", key).ConfigureAwait(false);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken).ConfigureAwait(false);
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpTestHost host, string path, string? apiKey, string? token = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(path, UriKind.Relative));
        request.Headers.Add("X-Tenant-Id", s_tenant.ToString());
        if (apiKey is not null)
        {
            request.Headers.Add("X-Api-Key", apiKey);
        }

        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return await host.Client.SendAsync(request, TestContext.Current.CancellationToken).ConfigureAwait(false);
    }

    // The actor of the request's execution context; anonymous endpoints, so that the actor of any caller is seen.
    private static void Map(WebApplication app)
    {
        app.MapGet("/whoami", static (IExecutionContextAccessor context) => TypedResults.Ok(new
        {
            Kind = context.Current.Actor.Kind.ToString(),
            UserId = context.Current.Actor.UserId?.ToString(),
            context.Current.Actor.Name,
            Methods = context.Current.Actor.AuthenticationMethods,
        })).AllowAnonymous();
        app.MapGet("/scheme", static async (HttpContext context) =>
            (await context.AuthenticateAsync().ConfigureAwait(false)).Ticket?.AuthenticationScheme ?? "none").AllowAnonymous();
        app.MapGet("/export", [RequirePermission("sessions", "export")] static () => TypedResults.Ok());
    }

    private string Create(Principal owner, DateTimeOffset? expiresAt = null)
    {
        var created = new ApiKeys(_ring).Create(owner, expiresAt ?? _time.GetUtcNow().AddDays(1));
        _stored[created.Stored.KeyId] = created.Stored;
        return created.Key;
    }

    private async Task<HttpTestHost> StartAsync(bool enabled)
    {
        _host = new HttpTestHost(Map, AddServices, builder =>
        {
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Auth:Jwt:Authority"] = InProcessIssuer.Authority,
                ["Auth:Jwt:Audiences:0"] = InProcessIssuer.Audience,
                ["Auth:ApiKey:Enabled"] = enabled ? "true" : "false",
            });
            builder.AddYafHttp(static http => http.AddAuthentication());
            builder.Services.ConfigureAll<JwtBearerOptions>(options => options.BackchannelHttpHandler = _issuer.MetadataHandler);
        });
        await _host.StartAsync().ConfigureAwait(false);
        return _host;
    }

    private void AddServices(IServiceCollection services) => services
        .AddSingleton<IPermissionEvaluator>(new GrantsExportToTheOwner())
        .AddSingleton<TimeProvider>(_time)
        .AddYafApplication(static _ => { })
        .AddSingleton<ISecurityEventRecorder>(new CapturingRecorder(_events))
        .AddSingleton(_store ?? new DictionaryStore(_stored))
        .AddScoped<IKeyRing>(_ => _ring);

    // Grants sessions/export in the test's tenant to the owner's user id only, and access to the tenant to every caller.
    private sealed class GrantsExportToTheOwner : IPermissionEvaluator
    {
        public ValueTask<bool> HoldsAsync(Principal principal, TenantId tenant, string feature, string permission, CancellationToken ct) =>
            ValueTask.FromResult(tenant == s_tenant && principal.UserId == s_ownerId && (feature, permission) == ("sessions", "export"));

        public ValueTask<bool> HasAnyAsync(Principal principal, TenantId tenant, CancellationToken ct) => ValueTask.FromResult(tenant == s_tenant);
    }

    private sealed class DictionaryStore(Dictionary<string, StoredApiKey> stored) : IApiKeyStore
    {
        public ValueTask<StoredApiKey?> FindAsync(string keyId, CancellationToken ct) => ValueTask.FromResult(stored.GetValueOrDefault(keyId));
    }

    private sealed class AnyIdStore(StoredApiKey stored) : IApiKeyStore
    {
        public ValueTask<StoredApiKey?> FindAsync(string keyId, CancellationToken ct) => ValueTask.FromResult<StoredApiKey?>(stored);
    }

    private sealed class CapturingRecorder(List<SecurityEvent> events) : ISecurityEventRecorder
    {
        public void Record(SecurityEvent securityEvent) => events.Add(securityEvent);
    }

    // One generated pepper key; only Hmac and CurrentKeyId are used by API keys. Http.Tests does not reference YAF.Infrastructure.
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
