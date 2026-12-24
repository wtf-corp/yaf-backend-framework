using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Microsoft.IdentityModel.Tokens;
using YAF.Application;
using YAF.Application.Context;
using YAF.Application.Security;
using YAF.Application.Security.Protection;
using YAF.Core.Ids;
using YAF.Http;
using YAF.Http.Authentication;
using YAF.Http.RateLimiting;

namespace Http.Tests.Authentication;

// 09 §3, §8; 08 §6 row "Failed credentials"; plan 0038 Q7 (a) and deviation 8: every refused credential counts against the client address,
// five per minute in a fixed window. Over the limit a request with a credential is refused unchecked, with 429 core.authentication.throttled
// and Retry-After, and authn.throttled once per address and window. Each test has a host of its own, so its counts start at zero.
public sealed class FailedCredentialTests : IAsyncDisposable
{
    private const string Malformed = "yaf_malformed";

    private readonly FakeTimeProvider _time = new(DateTimeOffset.UtcNow);
    private readonly InProcessIssuer _issuer = new();
    private readonly PepperRing _ring = new();
    private readonly Dictionary<string, StoredApiKey> _stored = [];
    private readonly List<SecurityEvent> _events = [];
    private int _lookups;
    private HttpTestHost? _host;

    [Fact]
    public async Task TheSixthBadTokenInAMinute_IsRefusedWithoutValidation()
    {
        using var sixth = await SixthAsync(await StartAsync(), token: _issuer.CreateToken(static token => token.Audience = "another-api"));

        sixth.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        Failed().Should().HaveCount(5);
    }

    [Fact]
    public async Task TheSixthUnknownKey_IsRefusedWithoutALookup()
    {
        using var sixth = await SixthAsync(await StartAsync(), apiKey: Presented("UnknownKey"));

        sixth.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        _lookups.Should().Be(5);
    }

    [Fact]
    public async Task TheSixthWrongSecretForAKnownKey_IsRefusedWithoutALookup()
    {
        using var sixth = await SixthAsync(await StartAsync(), apiKey: Presented("InvalidSecret"));

        sixth.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        Failed().Should().HaveCount(5);
    }

    [Theory]
    [InlineData("Malformed")]
    [InlineData("UnknownKey")]
    [InlineData("UnknownPepperKey")]
    [InlineData("InvalidSecret")]
    [InlineData("Expired")]
    public async Task EachApiKeyRefusalKind_Counts(string kind)
    {
        using var sixth = await SixthAsync(await StartAsync(), apiKey: Presented(kind));

        Failed().Should().HaveCount(5).And.AllSatisfy(recorded => recorded.Reason.Should().Be(kind));
        sixth.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AnExpiredOrWronglySignedToken_Counts(bool expired)
    {
        using var otherKey = RSA.Create(2048);
        var past = DateTime.UtcNow.AddMinutes(-30);
        var token = _issuer.CreateToken(token =>
        {
            if (expired)
            {
                (token.IssuedAt, token.NotBefore, token.Expires) = (past, past, past.AddMinutes(10));
            }
            else
            {
                token.SigningCredentials = new SigningCredentials(new RsaSecurityKey(otherKey) { KeyId = token.SigningCredentials.Key.KeyId }, SecurityAlgorithms.RsaSha256);
            }
        });

        using var sixth = await SixthAsync(await StartAsync(), token: token);

        sixth.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
    }

    [Fact]
    public async Task Throttled_Is429WithRetryAfter()
    {
        var host = await StartAsync();
        (await SixthAsync(host, apiKey: Malformed)).Dispose();
        _time.Advance(TimeSpan.FromSeconds(20));

        using var bearer = await SendAsync(host, token: _issuer.CreateToken());
        using var apiKey = await SendAsync(host, apiKey: Malformed);

        foreach (var response in new[] { bearer, apiKey })
        {
            response.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter!.Delta.Should().Be(TimeSpan.FromSeconds(40));
            response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
            var problem = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
            problem.GetProperty("code").GetString().Should().Be(HttpErrors.CredentialsThrottled.Code);
        }
    }

    [Fact]
    public async Task AuthnThrottled_IsRecordedOncePerWindow()
    {
        var host = await StartAsync();
        for (var i = 0; i < 15; i++)
        {
            _time.Advance(i == 8 ? TimeSpan.FromMinutes(1) : TimeSpan.Zero);
            using var response = await SendAsync(host, apiKey: Malformed);
        }

        var recorded = _events.Where(static recorded => recorded.Type == SecurityEventTypes.AuthnThrottled).ToList();
        recorded.Should().HaveCount(2).And.AllSatisfy(static recorded => (recorded.Severity, recorded.Outcome, recorded.Reason)
            .Should().Be((SecurityEventSeverity.Warning, SecurityEventOutcome.Denied, HttpErrors.CredentialsThrottled.Code)));
    }

    [Fact]
    public async Task AGoodCredentialAfterTheWindow_Passes()
    {
        var host = await StartAsync();
        using var during = await SixthAsync(host, apiKey: Malformed);
        _time.Advance(TimeSpan.FromMinutes(1));

        using var after = await SendAsync(host, token: _issuer.CreateToken());

        (during.StatusCode, after.StatusCode).Should().Be((HttpStatusCode.TooManyRequests, HttpStatusCode.OK));
    }

    [Fact]
    public async Task ARequestWithoutACredential_IsNotCounted()
    {
        var host = await StartAsync();
        for (var i = 0; i < 10; i++)
        {
            using var anonymous = await SendAsync(host);
        }

        using var sixth = await SixthAsync(host, apiKey: Malformed);

        sixth.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
    }

    [Fact]
    public async Task TwoAddresses_AreCountedApart()
    {
        var host = await StartAsync();
        (await SixthAsync(host, apiKey: Malformed, address: "203.0.113.7")).Dispose();

        using var other = await SendAsync(host, apiKey: Malformed, address: "203.0.113.8");
        using var again = await SendAsync(host, apiKey: Malformed, address: "203.0.113.7");

        (other.StatusCode, again.StatusCode).Should().Be((HttpStatusCode.Unauthorized, HttpStatusCode.TooManyRequests));
    }

    [Fact]
    public async Task RequestsWithoutARemoteAddress_ShareOnePartition()
    {
        // Fail closed: an unknown address is no way around the limit.
        using var sixth = await SixthAsync(await StartAsync(noRemoteAddress: true), apiKey: Malformed);

        sixth.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
    }

    [Fact]
    public async Task AddAuthenticationAlone_InstallsTheThrottle()
    {
        // StartAsync calls AddAuthentication, not AddRateLimiting, and sets no RateLimiting key.
        var host = await StartAsync();

        using var sixth = await SixthAsync(host, apiKey: Malformed);

        host.Services.GetRequiredService<IOptions<RateLimitingOptions>>().Value.FailedCredentials.PermitsPerMinute.Should().Be(5);
        sixth.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
    }

    public async ValueTask DisposeAsync()
    {
        if (_host is not null)
        {
            await _host.DisposeAsync().ConfigureAwait(false);
        }

        _issuer.Dispose();
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpTestHost host, string? token = null, string? apiKey = null, string? address = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri("/protected", UriKind.Relative));
        request.Headers.Authorization = token is null ? null : new AuthenticationHeaderValue("Bearer", token);
        foreach (var (name, value) in new[] { ("X-Api-Key", apiKey), ("X-Forwarded-For", address) }.Where(static header => header.Item2 is not null))
        {
            request.Headers.Add(name, value);
        }

        return await host.Client.SendAsync(request, TestContext.Current.CancellationToken).ConfigureAwait(false);
    }

    // Sends a credential five times, each refused with 401, and returns the answer to the sixth.
    private static async Task<HttpResponseMessage> SixthAsync(HttpTestHost host, string? token = null, string? apiKey = null, string? address = null)
    {
        for (var i = 0; i < 5; i++)
        {
            using var refused = await SendAsync(host, token, apiKey, address).ConfigureAwait(false);
            refused.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        }

        return await SendAsync(host, token, apiKey, address).ConfigureAwait(false);
    }

    private List<SecurityEvent> Failed() => [.. _events.Where(static recorded => recorded.Type == SecurityEventTypes.AuthnFailed)];

    // A key that the handler refuses with the given kind.
    private string Presented(string kind)
    {
        var created = new ApiKeys(_ring).Create(Principal.User(UserId.New()), _time.GetUtcNow().AddMinutes(kind == "Expired" ? -1 : 1));
        var stored = created.Stored;
        _stored[stored.KeyId] = kind == "UnknownPepperKey"
            ? new StoredApiKey(stored.KeyId, stored.Salt, stored.Hash, "gone", stored.ExpiresAt, stored.Owner)
            : stored;
        return kind switch
        {
            "Malformed" => Malformed,
            "UnknownKey" => created.Key.Replace(stored.KeyId, new string('0', 32), StringComparison.Ordinal),
            "InvalidSecret" => created.Key[..^4] + (created.Key.EndsWith("AAAA", StringComparison.Ordinal) ? "BBBA" : "AAAA"),
            _ => created.Key,
        };
    }

    private async Task<HttpTestHost> StartAsync(bool noRemoteAddress = false)
    {
        _host = new HttpTestHost(
            static app => app.MapGet("/protected", static () => TypedResults.Ok()).RequireAuthorization(),
            services =>
            {
                services.AddSingleton<TimeProvider>(_time).AddYafApplication(static _ => { })
                    .AddSingleton<ISecurityEventRecorder>(new CapturingRecorder(_events))
                    .AddSingleton<IApiKeyStore>(new CountingStore(this))
                    .AddScoped<IKeyRing>(_ => _ring);
                if (noRemoteAddress)
                {
                    services.AddSingleton<IStartupFilter>(new NoRemoteAddress());
                }
            },
            builder =>
            {
                builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Auth:Jwt:Authority"] = InProcessIssuer.Authority,
                    ["Auth:Jwt:Audiences:0"] = InProcessIssuer.Audience,
                    ["Auth:ApiKey:Enabled"] = "true",
                    ["Http:TrustedProxies:0"] = "127.0.0.1",
                });
                builder.AddYafHttp(static http => http.AddAuthentication());
                builder.Services.ConfigureAll<JwtBearerOptions>(options => options.BackchannelHttpHandler = _issuer.MetadataHandler);
            });
        await _host.StartAsync().ConfigureAwait(false);
        return _host;
    }

    private sealed class CountingStore(FailedCredentialTests test) : IApiKeyStore
    {
        public ValueTask<StoredApiKey?> FindAsync(string keyId, CancellationToken ct)
        {
            Interlocked.Increment(ref test._lookups);
            return ValueTask.FromResult(test._stored.GetValueOrDefault(keyId));
        }
    }

    private sealed class CapturingRecorder(List<SecurityEvent> events) : ISecurityEventRecorder
    {
        public void Record(SecurityEvent securityEvent) => events.Add(securityEvent);
    }

    // Takes the client's address off every request before the pipeline sees it, as a transport that reports none would.
    private sealed class NoRemoteAddress : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(static (context, following) =>
            {
                context.Connection.RemoteIpAddress = null;
                return following(context);
            });
            next(app);
        };
    }

    // One generated pepper key, p1; any other key id is unknown, as a pepper key that has left the ring.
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
