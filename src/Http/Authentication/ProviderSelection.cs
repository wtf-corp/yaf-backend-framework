using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;

namespace YAF.Http.Authentication;

/// <summary>
/// Chooses the bearer scheme of the provider that validates a token, by the token's issuer, when <see cref="JwtAuthOptions.Providers"/>
/// has an entry (<c>09</c> §3). Each provider has a scheme named after its section; the top level, when set, is the scheme
/// <c>Auth:Jwt</c>.
/// </summary>
/// <remarks>
/// The issuer is read from the token before any validation, so it only routes: the chosen scheme validates the token in full, its issuer
/// against the provider's metadata included. A token whose issuer is no provider's authority, or that cannot be read, goes to the first
/// scheme, which refuses it, so that it is answered as every refused token is. When the trusted <see cref="DevelopmentIssuer"/> is the
/// only issuer, its scheme is that first scheme.
/// </remarks>
internal sealed class ProviderSelection
{
    public const string TopLevelScheme = "Auth:Jwt";

    private const string BearerPrefix = "Bearer ";

    private static readonly JsonWebTokenHandler s_reader = new();

    private readonly Dictionary<string, string> _schemeByIssuer;
    private readonly string _fallback;

    // JwtAuthOptionsValidation has checked that every authority is set and that no two are alike, and that there is one unless the
    // development issuer is trusted.
    public ProviderSelection(IOptions<JwtAuthOptions> authOptions, DevelopmentIssuer? developmentIssuer = null)
    {
        var auth = authOptions.Value;
        var providers = auth.Providers.Select(provider => (Name: SectionOf(provider.Key), provider.Value.Authority));
        var schemes = (HasTopLevel(auth, developmentIssuer) ? providers.Prepend((Name: TopLevelScheme, auth.Authority)) : providers).ToList();
        _schemeByIssuer = schemes.ToDictionary(scheme => Normalize(scheme.Authority!.AbsoluteUri), scheme => scheme.Name, StringComparer.Ordinal);
        _fallback = schemes.Count > 0 ? schemes[0].Name : DevelopmentIssuer.Issuer;
    }

    /// <summary>The section of a provider's settings, which is also the name of its bearer scheme.</summary>
    public static string SectionOf(string provider) => $"{TopLevelScheme}:Providers:{provider}";

    /// <summary>
    /// Whether the top-level authority and audiences are a provider: when either is set, and otherwise when there are no providers and the
    /// <paramref name="developmentIssuer"/> is not trusted.
    /// </summary>
    public static bool HasTopLevel(JwtAuthOptions auth, DevelopmentIssuer? developmentIssuer) =>
        auth.Authority is not null || auth.Audiences.Count > 0 || (auth.Providers.Count == 0 && developmentIssuer is not { IsTrusted: true });

    /// <summary>An issuer or authority as the two are compared: <c>https://id.example/</c> and <c>https://id.example</c> are one.</summary>
    public static string Normalize(string issuer) => issuer.TrimEnd('/');

    /// <summary>The forward selector of the policy scheme <c>Bearer</c>.</summary>
    public static string Select(HttpContext context) => context.RequestServices.GetRequiredService<ProviderSelection>().SchemeOf(context.Request);

    private string SchemeOf(HttpRequest request)
    {
        var authorization = request.Headers.Authorization.ToString();
        var token = authorization.StartsWith(BearerPrefix, StringComparison.OrdinalIgnoreCase) ? authorization[BearerPrefix.Length..].Trim() : "";
        if (!s_reader.CanReadToken(token))
        {
            return _fallback;
        }

        try
        {
            return _schemeByIssuer.GetValueOrDefault(Normalize(s_reader.ReadJsonWebToken(token).Issuer), _fallback);
        }
        catch (ArgumentException)
        {
            // Compact in form but not decodable; the fallback scheme refuses it.
            return _fallback;
        }
    }
}
