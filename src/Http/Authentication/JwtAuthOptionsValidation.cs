using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace YAF.Http.Authentication;

/// <summary>
/// Refuses bearer settings that are unsafe or incomplete when the host starts (<c>09</c> §1 S3, §3): no authority, an authority that is
/// not HTTPS outside Development, no audience, an algorithm outside the asymmetric families, or two providers with one authority. The top
/// level and each provider are checked alike; the top level may be left out when a provider is set, or in Development when the key of
/// <see cref="DevelopmentIssuer"/> is trusted. Every problem is reported, each naming its key.
/// </summary>
internal sealed class JwtAuthOptionsValidation(IHostEnvironment environment, DevelopmentIssuer? developmentIssuer = null) : IValidateOptions<JwtAuthOptions>
{
    private const string Section = "Auth:Jwt";

    // RSA, RSA-PSS and ECDSA with SHA-2 (RFC 7518 §3.1); "none" and the HMAC algorithms are outside them.
    private static readonly string[] s_asymmetric = ["RS256", "RS384", "RS512", "PS256", "PS384", "PS512", "ES256", "ES384", "ES512"];

    public ValidateOptionsResult Validate(string? name, JwtAuthOptions options)
    {
        List<string> failures = [];
        Dictionary<string, string> authorities = new(StringComparer.Ordinal);
        if (ProviderSelection.HasTopLevel(options, developmentIssuer))
        {
            CheckProvider(Section, options.Authority, options.Audiences, authorities, failures);
        }

        foreach (var (provider, settings) in options.Providers)
        {
            CheckProvider(ProviderSelection.SectionOf(provider), settings.Authority, settings.Audiences, authorities, failures);
        }

        var refused = options.Algorithms.Where(algorithm => !s_asymmetric.Contains(algorithm, StringComparer.Ordinal)).ToList();
        if (refused.Count > 0)
        {
            failures.Add(
                $"{Section}:Algorithms may list only asymmetric algorithms ({string.Join(", ", s_asymmetric)}); "
                + $"{string.Join(", ", refused)} is not one of them.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    // `authorities` maps each authority seen so far, compared as ProviderSelection compares an issuer, to the section that set it.
    private void CheckProvider(string section, Uri? authority, IList<string> audiences, Dictionary<string, string> authorities, List<string> failures)
    {
        if (authority is not { IsAbsoluteUri: true })
        {
            failures.Add($"{section}:Authority must be set to the absolute address of the identity provider.");
        }
        else if (authority.Scheme != Uri.UriSchemeHttps && !environment.IsDevelopment())
        {
            failures.Add($"{section}:Authority must be an HTTPS address outside Development, so that the signing keys are read over HTTPS.");
        }
        else if (!authorities.TryAdd(ProviderSelection.Normalize(authority.AbsoluteUri), section))
        {
            var other = authorities[ProviderSelection.Normalize(authority.AbsoluteUri)];
            failures.Add($"{section}:Authority is also the value of {other}:Authority; the issuer of a token could not select one of them.");
        }

        if (!audiences.Any(audience => !string.IsNullOrWhiteSpace(audience)))
        {
            failures.Add($"{section}:Audiences must name at least one audience.");
        }
    }
}
