namespace YAF.Http.Authentication;

/// <summary>
/// One more identity provider whose tokens are accepted, bound from the section <c>Auth:Jwt:Providers:&lt;name&gt;</c> as an entry of
/// <see cref="JwtAuthOptions.Providers"/>. A token is validated by the provider whose authority is its issuer; the name is a label only.
/// </summary>
/// <remarks>
/// Every token of the provider is validated in full, as <see cref="JwtAuthOptions"/> describes, with the algorithms, clock skew and claim
/// names set there. Nothing else is taken from the top level: the provider has its own authority and its own audiences.
/// </remarks>
public sealed class JwtProviderOptions
{
    /// <summary>
    /// Gets or sets the address of the identity provider (key <c>Auth:Jwt:Providers:&lt;name&gt;:Authority</c>). Its OpenID Connect
    /// metadata names the issuer and the signing keys, and is read over HTTPS. No two providers have the same authority.
    /// </summary>
    public Uri? Authority { get; set; }

    /// <summary>
    /// Gets the audiences a token of the provider may be issued for (key <c>Auth:Jwt:Providers:&lt;name&gt;:Audiences</c>). A token for
    /// none of them is refused.
    /// </summary>
    public IList<string> Audiences { get; } = [];
}
