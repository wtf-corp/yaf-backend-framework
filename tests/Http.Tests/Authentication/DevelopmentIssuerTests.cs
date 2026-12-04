using System.Net;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using YAF.Http;
using YAF.Testing;

namespace Http.Tests.Authentication;

// 09 §3 (development issuer), plan 0018 Q2: the HS256 key that `dotnet user-jwts` writes to Authentication:Schemes:Bearer:SigningKeys is
// trusted for its issuer in Development only, and the host refuses to start with it in any other environment. The key is generated per
// test, in the form the tool writes it (research §4).
public sealed class DevelopmentIssuerTests : IAsyncDisposable
{
    private const string Issuer = "dotnet-user-jwts";

    private const string Audience = "http://localhost:5000";

    private readonly byte[] _key = RandomNumberGenerator.GetBytes(32);
    private BearerHost? _host;

    public ValueTask DisposeAsync() => _host?.DisposeAsync() ?? ValueTask.CompletedTask;

    [Fact]
    public async Task Development_AcceptsATokenSignedWithTheConfiguredKey()
    {
        var host = await StartAsync(Environments.Development);

        var (status, _) = await host.SendAsync(CreateToken(Issuer, Audience, Symmetric(_key)));

        status.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    [Control("S3")]
    public async Task Production_WithTheKeyConfigured_FailsStartup()
    {
        var start = () => StartAsync(Environments.Production);

        (await start.Should().ThrowAsync<OptionsValidationException>()).Which.Failures.Should().ContainSingle()
            .Which.Should().StartWith("Authentication:Schemes:Bearer:SigningKeys ").And.Contain("Development");
    }

    [Fact]
    [Control("S2")]
    public async Task Development_UnsignedToken_IsRefused()
    {
        var host = await StartAsync(Environments.Development);

        var (status, failure) = await host.SendAsync(CreateToken(Issuer, Audience, credentials: null));

        status.Should().Be(HttpStatusCode.Unauthorized);
        failure.Should().Be("SecurityTokenInvalidSignatureException");
    }

    [Fact]
    [Control("S2")]
    public async Task Development_OtherProviders_StillRefuseSymmetric()
    {
        var host = await StartAsync(Environments.Development);

        var (status, failure) = await host.SendAsync(CreateToken(InProcessIssuer.Authority, InProcessIssuer.Audience, Symmetric(_key)));

        // The provider of the token's issuer validates it, with the keys of its metadata only; the development key is not one of them.
        status.Should().Be(HttpStatusCode.Unauthorized);
        failure.Should().Be("SecurityTokenSignatureKeyNotFoundException");
    }

    // plan 0019 Q1 (a): in Development the tool's key is enough; Auth:Jwt may be left out, and only the tool's tokens are accepted.
    [Fact]
    public async Task Development_OnlyTheToolsKey_StartsAndAcceptsItsToken()
    {
        var host = await StartAsync(Environments.Development, withAuthority: false);

        var (status, _) = await host.SendAsync(CreateToken(Issuer, Audience, Symmetric(_key)));

        status.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    [Control("S2")]
    public async Task Development_OnlyTheToolsKey_RefusesATokenOfAnotherIssuer()
    {
        var host = await StartAsync(Environments.Development, withAuthority: false);

        var (status, failure) = await host.SendAsync(CreateToken(InProcessIssuer.Authority, Audience, Symmetric(_key)));

        // Signed with the tool's key and for its audience, but not by its issuer: the tool's scheme validates it and refuses the issuer.
        status.Should().Be(HttpStatusCode.Unauthorized);
        failure.Should().Be("SecurityTokenInvalidIssuerException");
    }

    [Fact]
    [Control("S3")]
    public async Task Production_NoAuthority_StillFailsStartup()
    {
        var start = () => StartAsync(Environments.Production, withAuthority: false);

        (await start.Should().ThrowAsync<OptionsValidationException>()).Which.Failures.Should()
            .Contain(failure => failure.StartsWith("Auth:Jwt:Authority must be set", StringComparison.Ordinal));
    }

    private static SigningCredentials Symmetric(byte[] key) => new(new SymmetricSecurityKey(key), SecurityAlgorithms.HmacSha256);

    private static string CreateToken(string issuer, string audience, SigningCredentials? credentials)
    {
        var now = TimeProvider.System.GetUtcNow().UtcDateTime;
        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = audience,
            Claims = new Dictionary<string, object> { ["sub"] = "user-0001" },
            IssuedAt = now,
            NotBefore = now,
            Expires = now.AddMinutes(10),
            SigningCredentials = credentials,
        });
    }

    // The in-process issuer as the top-level provider unless `withAuthority` is false, and the key and audience as `dotnet user-jwts`
    // writes them.
    private async Task<BearerHost> StartAsync(string environment, bool withAuthority = true)
    {
        _host = new BearerHost(builder =>
        {
            // The builder's environment is fixed to Production by the test host and is not the instance the services receive.
            builder.Environment.EnvironmentName = environment;
            builder.Services.AddSingleton<IHostEnvironment>(builder.Environment);
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Authentication:Schemes:Bearer:ValidAudiences:0"] = Audience,
                ["Authentication:Schemes:Bearer:ValidIssuer"] = Issuer,
                ["Authentication:Schemes:Bearer:SigningKeys:0:Id"] = "0a1b2c3d",
                ["Authentication:Schemes:Bearer:SigningKeys:0:Issuer"] = Issuer,
                ["Authentication:Schemes:Bearer:SigningKeys:0:Value"] = Convert.ToBase64String(_key),
                ["Authentication:Schemes:Bearer:SigningKeys:0:Length"] = "32",
            });
            if (withAuthority)
            {
                builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Auth:Jwt:Authority"] = InProcessIssuer.Authority,
                    ["Auth:Jwt:Audiences:0"] = InProcessIssuer.Audience,
                });
            }

            builder.AddYafHttp(http => http.AddAuthentication());

            // With the development issuer the top level has a scheme of its own; options are built after the host is assigned.
            builder.Services.ConfigureAll<JwtBearerOptions>(options => options.BackchannelHttpHandler = _host!.Issuer.MetadataHandler);
        });
        await _host.StartAsync().ConfigureAwait(false);
        return _host;
    }
}
