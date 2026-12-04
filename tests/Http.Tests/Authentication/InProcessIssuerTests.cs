using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using YAF.Http;

namespace Http.Tests.Authentication;

/// <summary>
/// YAF's bearer authentication against an <see cref="InProcessIssuer"/>: it reads the issuer's keys through the back channel, so a
/// token the issuer signs is accepted and one signed with another key is refused.
/// </summary>
public sealed class InProcessIssuerTests : IAsyncLifetime
{
    private readonly BearerHost _host = new(AddBearer);

    [Fact]
    public async Task IssuedToken_IsAcceptedThroughTheBackChannel()
    {
        var token = _host.Issuer.CreateToken();

        var (status, _) = await _host.SendAsync(token).ConfigureAwait(true);

        status.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task TokenSignedWithAnotherKey_IsRefused()
    {
        using var otherIssuer = new InProcessIssuer();
        var token = otherIssuer.CreateToken();

        var (status, body) = await _host.SendAsync(token).ConfigureAwait(true);

        status.Should().Be(HttpStatusCode.Unauthorized);
        body.Should().Be("SecurityTokenInvalidSignatureException");
    }

    public ValueTask InitializeAsync() => _host.StartAsync();

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    // YAF's bearer authentication, which UseYafHttp requires (09 §3), configured for the issuer.
    private static void AddBearer(WebApplicationBuilder builder)
    {
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Auth:Jwt:Authority"] = InProcessIssuer.Authority,
            ["Auth:Jwt:Audiences:0"] = InProcessIssuer.Audience,
        });
        builder.AddYafHttp(static http => http.AddAuthentication());
    }
}
