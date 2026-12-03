namespace YAF.Http.Authentication;

/// <summary>
/// The names of the claims YAF reads from a validated bearer token. Bound from the section <c>Auth:Jwt:Claims</c> as part of
/// <see cref="JwtAuthOptions"/>. Claim names are never mapped: each name here is the claim's name in the token, as the identity provider
/// writes it.
/// </summary>
public sealed class JwtClaimOptions
{
    /// <summary>Gets or sets the claim that holds the subject (key <c>Auth:Jwt:Claims:Subject</c>). The default is <c>sub</c>.</summary>
    public string Subject { get; set; } = "sub";

    /// <summary>Gets or sets the claim that holds the tenant or tenants of the caller (key <c>Auth:Jwt:Claims:Tenant</c>). The default is <c>tenant</c>.</summary>
    public string Tenant { get; set; } = "tenant";

    /// <summary>
    /// Gets or sets the claim that lists the methods the caller authenticated with (key <c>Auth:Jwt:Claims:AuthenticationMethods</c>). The
    /// default is <c>amr</c>.
    /// </summary>
    public string AuthenticationMethods { get; set; } = "amr";

    /// <summary>
    /// Gets or sets the claim that names the authentication context class (key <c>Auth:Jwt:Claims:AuthenticationContext</c>). The default
    /// is <c>acr</c>.
    /// </summary>
    public string AuthenticationContext { get; set; } = "acr";

    /// <summary>
    /// Gets or sets the claim whose presence marks a token of a service rather than of a user, and whose value is the service's name (key
    /// <c>Auth:Jwt:Claims:Service</c>). The default is <see langword="null"/>: no token is taken for a service's.
    /// </summary>
    public string? Service { get; set; }
}
