using System.ComponentModel.DataAnnotations;

namespace YAF.Http.Authentication;

/// <summary>
/// Bearer authentication with JSON web tokens of an OpenID Connect provider. Bound from the section <c>Auth:Jwt</c> by
/// <see cref="YafHttpBuilder.AddAuthentication"/>.
/// </summary>
/// <remarks>
/// Every token is validated in full, in every environment: its signature with a key of the provider's metadata, its issuer, one of
/// <see cref="Audiences"/>, its lifetime within <see cref="ClockSkew"/>, its algorithm against <see cref="Algorithms"/> and its type
/// (<c>JWT</c> or <c>at+jwt</c>). A token without a signature or without an expiry is refused. There is no setting that turns a check off.
/// </remarks>
public sealed class JwtAuthOptions
{
    /// <summary>
    /// Gets or sets the address of the identity provider (key <c>Auth:Jwt:Authority</c>). Its OpenID Connect metadata document, at
    /// <c>.well-known/openid-configuration</c> below it, names the issuer and the signing keys, and is read over HTTPS. There is no default.
    /// </summary>
    public Uri? Authority { get; set; }

    /// <summary>Gets the audiences a token may be issued for (key <c>Auth:Jwt:Audiences</c>). A token for none of them is refused.</summary>
    public IList<string> Audiences { get; } = [];

    /// <summary>
    /// Gets or sets how far the clocks of the provider and the service may differ when the lifetime of a token is checked (key
    /// <c>Auth:Jwt:ClockSkew</c>). The default is 60 seconds.
    /// </summary>
    public TimeSpan ClockSkew { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>
    /// Gets the signature algorithms a token may use (key <c>Auth:Jwt:Algorithms</c>). The default is <c>RS256</c>, <c>ES256</c> and
    /// <c>PS256</c>; a configured list replaces it. An unsigned token (<c>none</c>) is never accepted.
    /// </summary>
    [MinLength(1)]
    public IList<string> Algorithms { get; } = ["RS256", "ES256", "PS256"];

    /// <summary>Gets the names of the claims YAF reads from a token (section <c>Auth:Jwt:Claims</c>).</summary>
    public JwtClaimOptions Claims { get; } = new();

    /// <summary>
    /// Gets further identity providers by name (section <c>Auth:Jwt:Providers</c>). A token is validated by the provider whose authority is
    /// its issuer, and a token of no provider's issuer is refused. With a provider, <see cref="Authority"/> and <see cref="Audiences"/> may
    /// be left out; when either is set, the top level is one more provider. <see cref="Algorithms"/>, <see cref="ClockSkew"/> and
    /// <see cref="Claims"/> apply to every provider.
    /// </summary>
    public IDictionary<string, JwtProviderOptions> Providers { get; } = new Dictionary<string, JwtProviderOptions>(StringComparer.Ordinal);
}
