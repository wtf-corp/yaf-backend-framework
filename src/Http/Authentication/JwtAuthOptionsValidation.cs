using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace YAF.Http.Authentication;

/// <summary>
/// Refuses bearer settings that are unsafe or incomplete when the host starts (<c>09</c> §1 S3, §3): no authority, an authority that is
/// not HTTPS outside Development, no audience, or an algorithm outside the asymmetric families. Every problem is reported, each naming its
/// key.
/// </summary>
internal sealed class JwtAuthOptionsValidation(IHostEnvironment environment) : IValidateOptions<JwtAuthOptions>
{
    private const string Section = "Auth:Jwt";

    // RSA, RSA-PSS and ECDSA with SHA-2 (RFC 7518 §3.1); "none" and the HMAC algorithms are outside them.
    private static readonly string[] s_asymmetric = ["RS256", "RS384", "RS512", "PS256", "PS384", "PS512", "ES256", "ES384", "ES512"];

    public ValidateOptionsResult Validate(string? name, JwtAuthOptions options)
    {
        List<string> failures = [];
        if (options.Authority is not { IsAbsoluteUri: true } authority)
        {
            failures.Add($"{Section}:Authority must be set to the absolute address of the identity provider.");
        }
        else if (authority.Scheme != Uri.UriSchemeHttps && !environment.IsDevelopment())
        {
            failures.Add($"{Section}:Authority must be an HTTPS address outside Development, so that the signing keys are read over HTTPS.");
        }

        if (!options.Audiences.Any(audience => !string.IsNullOrWhiteSpace(audience)))
        {
            failures.Add($"{Section}:Audiences must name at least one audience.");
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
}
