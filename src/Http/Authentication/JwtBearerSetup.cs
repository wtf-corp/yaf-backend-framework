using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace YAF.Http.Authentication;

/// <summary>
/// Configures the JWT bearer scheme from <see cref="JwtAuthOptions"/>: the issuer and the keys come from the authority's metadata, and
/// signature, issuer, audience, lifetime, algorithm and type are all required (<c>09</c> §3). The metadata is read over HTTPS outside
/// Development; <see cref="JwtAuthOptionsValidation"/> refuses to start with an authority that is not HTTPS there.
/// </summary>
internal sealed class JwtBearerSetup(IOptions<JwtAuthOptions> authOptions, IHostEnvironment environment) : IConfigureNamedOptions<JwtBearerOptions>
{
    private const string Section = "Auth:Jwt";

    /// <summary>
    /// Registers bearer authentication as the default scheme, bound to the section <c>Auth:Jwt</c>. Calling it again changes nothing.
    /// </summary>
    public static void Register(IHostApplicationBuilder builder)
    {
        var services = builder.Services;
        if (services.Any(service => service.ImplementationType == typeof(JwtBearerSetup)))
        {
            return;
        }

        var section = builder.Configuration.GetSection(Section);
        services.AddOptions<JwtAuthOptions>()
            .Bind(section)
            .Configure(auth => ReplaceAlgorithms(auth, section.GetSection(nameof(JwtAuthOptions.Algorithms))))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<JwtAuthOptions>, JwtAuthOptionsValidation>();
        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
        services.AddSingleton<IConfigureOptions<JwtBearerOptions>, JwtBearerSetup>();
    }

    public void Configure(JwtBearerOptions options) => Configure(Options.DefaultName, options);

    public void Configure(string? name, JwtBearerOptions options)
    {
        if (name != JwtBearerDefaults.AuthenticationScheme)
        {
            return;
        }

        var auth = authOptions.Value;
        options.Authority = auth.Authority?.AbsoluteUri;
        options.RequireHttpsMetadata = !environment.IsDevelopment();
        options.MapInboundClaims = false;
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidAudiences = [.. auth.Audiences],
            ValidateLifetime = true,
            ClockSkew = auth.ClockSkew,
            RequireExpirationTime = true,
            RequireSignedTokens = true,
            ValidateIssuerSigningKey = true,
            ValidAlgorithms = [.. auth.Algorithms],
            // The type of a JSON web token (RFC 7519) and of an OAuth 2.0 access token (RFC 9068).
            ValidTypes = ["JWT", "at+jwt"],
        };
    }

    // The binder adds the configured items to a list that already has items, so the default algorithms would stay allowed.
    private static void ReplaceAlgorithms(JwtAuthOptions auth, IConfigurationSection configured)
    {
        var algorithms = configured.Get<string[]>();
        if (algorithms is not { Length: > 0 })
        {
            return;
        }

        auth.Algorithms.Clear();
        foreach (var algorithm in algorithms)
        {
            auth.Algorithms.Add(algorithm);
        }
    }
}
