using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace YAF.Http.Authentication;

/// <summary>
/// The issuer of <c>dotnet user-jwts</c>, trusted in Development only (<c>09</c> §3). The tool signs with HS256 and writes its keys to
/// <c>Authentication:Schemes:Bearer:SigningKeys</c> (in user secrets) and its audiences to <c>Authentication:Schemes:Bearer:ValidAudiences</c>.
/// When a key is configured, in Development a bearer scheme of its own validates the tokens of the issuer <c>dotnet-user-jwts</c> in full,
/// with HS256 and the keys of that issuer; in any other environment the host does not start. In Development <c>Auth:Jwt:Authority</c> and
/// <c>Audiences</c> may then be left out, and the tokens of this issuer are the only ones accepted. Every other provider keeps the
/// asymmetric algorithms of <see cref="JwtAuthOptions.Algorithms"/>.
/// </summary>
/// <remarks>Checked against <c>JwtBearerConfigureOptions</c> of JwtBearer 11.0.0: a key's <c>Value</c> is base64 and its <c>Issuer</c> names the issuer it signs for.</remarks>
internal sealed class DevelopmentIssuer : IValidateOptions<JwtAuthOptions>
{
    /// <summary>The issuer of the tokens <c>dotnet user-jwts</c> creates, and the name of their bearer scheme.</summary>
    public const string Issuer = "dotnet-user-jwts";

    private const string Section = "Authentication:Schemes:Bearer";

    private static readonly JsonWebTokenHandler s_reader = new();

    private readonly List<SecurityKey> _keys = [];
    private readonly List<string> _audiences;
    private readonly List<string> _failures = [];

    private DevelopmentIssuer(IConfigurationSection bearer, IHostEnvironment environment)
    {
        IsTrusted = environment.IsDevelopment();
        _audiences = [.. bearer.GetSection("ValidAudiences").GetChildren().Select(audience => audience.Value).OfType<string>().Where(audience => audience.Length > 0)];
        if (!IsTrusted)
        {
            _failures.Add(
                $"{Section}:SigningKeys holds a key of dotnet user-jwts, which is trusted only in Development; remove it from the configuration "
                + $"of the environment {environment.EnvironmentName}.");
            return;
        }

        foreach (var key in bearer.GetSection("SigningKeys").GetChildren().Where(key => key["Issuer"] == Issuer))
        {
            try
            {
                _keys.Add(new SymmetricSecurityKey(Convert.FromBase64String(key["Value"] ?? "")));
            }
            catch (FormatException)
            {
                // Reported below when no key is usable; the value itself is never written anywhere.
            }
        }

        if (_keys.Count == 0)
        {
            _failures.Add($"{Section}:SigningKeys has no key of the issuer {Issuer} with a base64 Value.");
        }

        if (_audiences.Count == 0)
        {
            _failures.Add($"{Section}:ValidAudiences must name at least one audience for the issuer {Issuer}.");
        }
    }

    /// <summary>Whether the issuer has a bearer scheme: the environment is Development.</summary>
    public bool IsTrusted { get; }

    /// <summary>The development issuer of <paramref name="configuration"/>, or <see langword="null"/> when no signing key is configured.</summary>
    public static DevelopmentIssuer? Read(IConfiguration configuration, IHostEnvironment environment)
    {
        var bearer = configuration.GetSection(Section);
        return bearer.GetSection("SigningKeys").GetChildren().Any() ? new DevelopmentIssuer(bearer, environment) : null;
    }

    /// <summary>
    /// The forward selector of the policy scheme <c>Bearer</c> while the issuer is trusted: its scheme for a token of the issuer
    /// <c>dotnet-user-jwts</c>, the scheme <see cref="ProviderSelection"/> chooses for any other token. The issuer only routes; the scheme
    /// validates the token in full.
    /// </summary>
    public static string Select(HttpContext context)
    {
        var authorization = context.Request.Headers.Authorization.ToString();
        var token = authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? authorization["Bearer ".Length..].Trim() : "";
        return s_reader.CanReadToken(token) && IssuerOf(token) == Issuer ? Issuer : ProviderSelection.Select(context);
    }

    /// <summary>Validates the tokens of the issuer as every token is validated, with HS256 and the issuer's keys in place of metadata.</summary>
    public void Configure(JwtBearerOptions options, TimeSpan clockSkew)
    {
        options.MapInboundClaims = false;
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = Issuer,
            ValidateAudience = true,
            ValidAudiences = _audiences,
            ValidateLifetime = true,
            ClockSkew = clockSkew,
            RequireExpirationTime = true,
            RequireSignedTokens = true,
            ValidateIssuerSigningKey = true,
            IssuerSigningKeys = _keys,
            ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
            ValidTypes = ["JWT"],
        };
    }

    public ValidateOptionsResult Validate(string? name, JwtAuthOptions options) =>
        _failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(_failures);

    private static string? IssuerOf(string token)
    {
        try
        {
            return s_reader.ReadJsonWebToken(token).Issuer;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }
}
