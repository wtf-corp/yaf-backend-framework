using System.Net;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.IdentityModel.Tokens;
using YAF.Http;
using YAF.Testing;

namespace Http.Tests.Authentication;

// 09 §3: signature, issuer, audience, lifetime, algorithm and typ are always validated; claim names are not mapped. xUnit creates an
// instance per test, so each test has a host, and an issuer key, of its own.
public sealed class BearerValidationTests : IAsyncLifetime
{
    private readonly BearerHost _host = new(AddYafAuthentication);

    public ValueTask InitializeAsync() => _host.StartAsync();

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    [Fact]
    public async Task ValidToken_Authenticates()
    {
        var token = _host.Issuer.CreateToken();

        var (status, _) = await _host.SendAsync(token);

        status.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    [Control("S2")]
    public async Task Unsigned_IsRefused()
    {
        var token = _host.Issuer.CreateToken(static token => token.SigningCredentials = null);

        var (status, failure) = await _host.SendAsync(token);

        status.Should().Be(HttpStatusCode.Unauthorized);
        failure.Should().Be("SecurityTokenInvalidSignatureException");
    }

    [Fact]
    [Control("S2")]
    public async Task SymmetricWithThePublicKey_IsRefused()
    {
        var token = _host.Issuer.CreateToken(token => token.SigningCredentials = _host.Issuer.SymmetricWithThePublicKey);

        var (status, failure) = await _host.SendAsync(token);

        status.Should().Be(HttpStatusCode.Unauthorized);
        failure.Should().Be("SecurityTokenInvalidSignatureException");
    }

    [Fact]
    [Control("S2")]
    public async Task WrongIssuer_IsRefused()
    {
        var token = _host.Issuer.CreateToken(static token => token.Issuer = "https://other-issuer.example.test/");

        var (status, failure) = await _host.SendAsync(token);

        status.Should().Be(HttpStatusCode.Unauthorized);
        failure.Should().Be("SecurityTokenInvalidIssuerException");
    }

    [Fact]
    [Control("S2")]
    public async Task WrongAudience_IsRefused()
    {
        var token = _host.Issuer.CreateToken(static token => token.Audience = "other-api");

        var (status, failure) = await _host.SendAsync(token);

        status.Should().Be(HttpStatusCode.Unauthorized);
        failure.Should().Be("SecurityTokenInvalidAudienceException");
    }

    [Fact]
    [Control("S2")]
    public async Task Expired_IsRefused()
    {
        var now = TimeProvider.System.GetUtcNow().UtcDateTime;
        var token = _host.Issuer.CreateToken(token =>
        {
            token.IssuedAt = now.AddMinutes(-10);
            token.NotBefore = now.AddMinutes(-10);
            token.Expires = now.AddMinutes(-5);
        });

        var (status, failure) = await _host.SendAsync(token);

        status.Should().Be(HttpStatusCode.Unauthorized);
        failure.Should().Be("SecurityTokenExpiredException");
    }

    [Fact]
    [Control("S2")]
    public async Task NotYetValid_IsRefused()
    {
        var now = TimeProvider.System.GetUtcNow().UtcDateTime;
        var token = _host.Issuer.CreateToken(token =>
        {
            token.NotBefore = now.AddMinutes(5);
            token.Expires = now.AddMinutes(15);
        });

        var (status, failure) = await _host.SendAsync(token);

        status.Should().Be(HttpStatusCode.Unauthorized);
        failure.Should().Be("SecurityTokenNotYetValidException");
    }

    [Fact]
    [Control("S2")]
    public async Task WrongType_IsRefused()
    {
        var token = _host.Issuer.CreateToken(static token => token.TokenType = "foo");

        var (status, failure) = await _host.SendAsync(token);

        status.Should().Be(HttpStatusCode.Unauthorized);
        failure.Should().Be("SecurityTokenInvalidTypeException");
    }

    [Fact]
    public async Task ClaimNames_AreNotMapped()
    {
        var token = _host.Issuer.CreateToken();

        var (_, body) = await _host.SendAsync(token);

        var claimTypes = JsonSerializer.Deserialize<string[]>(body);
        claimTypes.Should().Contain("sub").And.NotContain(ClaimTypes.NameIdentifier);
    }

    [Fact]
    [Control("S2")]
    public async Task AlgorithmOutsideTheList_IsRefused()
    {
        var token = _host.Issuer.CreateToken(static token =>
            token.SigningCredentials = new SigningCredentials(token.SigningCredentials.Key, SecurityAlgorithms.RsaSha384));

        var (status, failure) = await _host.SendAsync(token);

        status.Should().Be(HttpStatusCode.Unauthorized);
        failure.Should().Be("SecurityTokenInvalidSignatureException");
    }

    [Fact]
    [Control("S2")]
    public async Task ConfiguredAlgorithms_ReplaceTheDefaults()
    {
        var host = new BearerHost(static builder => AddYafAuthentication(builder, "ES256"));
        await using (host.ConfigureAwait(true))
        {
            await host.StartAsync();

            var (status, failure) = await host.SendAsync(host.Issuer.CreateToken());

            status.Should().Be(HttpStatusCode.Unauthorized);
            failure.Should().Be("SecurityTokenInvalidSignatureException");
        }
    }

    private static void AddYafAuthentication(WebApplicationBuilder builder, string algorithm)
    {
        builder.Configuration.AddInMemoryCollection([new("Auth:Jwt:Algorithms:0", algorithm)]);
        AddYafAuthentication(builder);
    }

    private static void AddYafAuthentication(WebApplicationBuilder builder)
    {
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Auth:Jwt:Authority"] = InProcessIssuer.Authority,
            ["Auth:Jwt:Audiences:0"] = InProcessIssuer.Audience,
        });
        builder.AddYafHttp(http => http.AddAuthentication());
    }
}
