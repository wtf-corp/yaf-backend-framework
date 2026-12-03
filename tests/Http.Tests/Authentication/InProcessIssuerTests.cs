using System.Net;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace Http.Tests.Authentication;

/// <summary>
/// The stock ASP.NET bearer handler against an <see cref="InProcessIssuer"/>: it reads the issuer's keys through the back channel, so a
/// token the issuer signs is accepted and one signed with another key is refused.
/// </summary>
public sealed class InProcessIssuerTests : IAsyncLifetime
{
    private readonly BearerHost _host = new(AddStockBearer);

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

    private static void AddStockBearer(WebApplicationBuilder builder) =>
        builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
        {
            options.Authority = InProcessIssuer.Authority;
            options.Audience = InProcessIssuer.Audience;
        });
}
