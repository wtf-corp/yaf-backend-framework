using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using YAF.Application.Configuration;

namespace YAF.Http.Authentication;

/// <summary>
/// Configures the JWT bearer schemes from <see cref="JwtAuthOptions"/>: the issuer and the keys come from the authority's metadata, and
/// signature, issuer, audience, lifetime, algorithm and type are all required (<c>09</c> §3). Without providers the default scheme
/// <c>Bearer</c> is the one bearer scheme; with providers it is a policy scheme that forwards to the scheme of the token's issuer
/// (<see cref="ProviderSelection"/>), as it is when the key of <see cref="DevelopmentIssuer"/> is trusted; that key may then be the only
/// issuer, with no authority. The metadata is read over HTTPS outside Development; <see cref="JwtAuthOptionsValidation"/> refuses to start with an authority that is not HTTPS there.
/// With <c>Auth:ApiKey:Enabled</c> <c>Bearer</c> is that policy scheme with a single provider too, and it sends a request with the header
/// <c>X-Api-Key</c> to the scheme <see cref="ApiKeyDefaults.Scheme"/> (<see cref="ApiKeyAuthenticationHandler"/>); any other request is selected as before.
/// </summary>
internal sealed class JwtBearerSetup(IOptions<JwtAuthOptions> authOptions, IHostEnvironment environment, DevelopmentIssuer? developmentIssuer = null)
    : IConfigureNamedOptions<JwtBearerOptions>
{
    private const string Section = "Auth:Jwt";

    private const string ApiKeyEnabled = "Auth:ApiKey:Enabled";

    /// <summary>
    /// Registers bearer authentication as the default scheme, bound to the section <c>Auth:Jwt</c>, with one scheme per configured
    /// provider, and the API key scheme when <c>Auth:ApiKey:Enabled</c> is <see langword="true"/>. Calling it again changes nothing.
    /// The settings that choose the schemes are read from <paramref name="builder"/>'s configuration now; what was read is registered as
    /// the <see cref="AuthenticationRegistration"/> it returns.
    /// </summary>
    public static AuthenticationRegistration Register(IHostApplicationBuilder builder)
    {
        var services = builder.Services;
        if (services.FirstOrDefault(service => service.ServiceType == typeof(AuthenticationRegistration))?.ImplementationInstance
            is AuthenticationRegistration registered)
        {
            return registered;
        }

        var section = builder.Configuration.GetSection(Section);
        services.AddYafOptions<JwtAuthOptions>(Section)
            .Configure(auth => ReplaceAlgorithms(auth, section.GetSection(nameof(JwtAuthOptions.Algorithms))));
        services.AddSingleton<IValidateOptions<JwtAuthOptions>, JwtAuthOptionsValidation>();
        var developmentIssuer = DevelopmentIssuer.Read(builder.Configuration, builder.Environment);
        if (developmentIssuer is not null)
        {
            services.AddSingleton(developmentIssuer);
            services.AddSingleton<IValidateOptions<JwtAuthOptions>>(developmentIssuer);
        }

        var trusted = developmentIssuer?.IsTrusted == true;
        var apiKeys = builder.Configuration.GetValue<bool>(ApiKeyEnabled);
        var authentication = services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme);
        var providers = ProviderNames(builder.Configuration);
        var topLevelSet = TopLevelSet(builder.Configuration);
        var bearerAlone = providers.Count == 0 && !trusted && !apiKeys;
        var registration = new AuthenticationRegistration(bearerAlone ? null : topLevelSet, apiKeys, providers, developmentIssuer is not null);
        services.AddSingleton(registration);
        if (bearerAlone)
        {
            authentication.AddJwtBearer();
        }
        else
        {
            services.AddSingleton<ProviderSelection>();
            Func<HttpContext, string> bearer = trusted ? DevelopmentIssuer.Select : ProviderSelection.Select;
            authentication.AddPolicyScheme(
                JwtBearerDefaults.AuthenticationScheme,
                displayName: null,
                policy => policy.ForwardDefaultSelector = apiKeys
                    ? context => context.Request.Headers.ContainsKey(ApiKeyAuthenticationHandler.Header) ? ApiKeyDefaults.Scheme : bearer(context)
                    : bearer);
            if (apiKeys)
            {
                services.AddScoped<ApiKeys>();
                services.AddSingleton<ApiKeyCache>();
                authentication.AddScheme<AuthenticationSchemeOptions, ApiKeyAuthenticationHandler>(ApiKeyDefaults.Scheme, configureOptions: null);
            }

            // Here there are providers, a trusted development issuer or API keys, and the top level is a provider only when it is set.
            if (topLevelSet)
            {
                authentication.AddJwtBearer(ProviderSelection.TopLevelScheme);
            }

            foreach (var provider in providers)
            {
                authentication.AddJwtBearer(ProviderSelection.SectionOf(provider));
            }

            if (trusted)
            {
                authentication.AddJwtBearer(DevelopmentIssuer.Issuer);
            }
        }

        services.AddSingleton<IConfigureOptions<JwtBearerOptions>, JwtBearerSetup>();
        return registration;
    }

    /// <summary>Whether <c>Auth:Jwt:Authority</c> or <c>Auth:Jwt:Audiences</c> is set in <paramref name="configuration"/>.</summary>
    public static bool TopLevelSet(IConfiguration configuration)
    {
        var section = configuration.GetSection(Section);
        return section[nameof(JwtAuthOptions.Authority)] is not null || section.GetSection(nameof(JwtAuthOptions.Audiences)).GetChildren().Any();
    }

    /// <summary>The names of the providers under <c>Auth:Jwt:Providers</c> in <paramref name="configuration"/>.</summary>
    public static List<string> ProviderNames(IConfiguration configuration) =>
        [.. configuration.GetSection(Section).GetSection(nameof(JwtAuthOptions.Providers)).GetChildren().Select(provider => provider.Key)];

    public void Configure(JwtBearerOptions options) => Configure(Options.DefaultName, options);

    public void Configure(string? name, JwtBearerOptions options)
    {
        var auth = authOptions.Value;
        if (name == DevelopmentIssuer.Issuer && developmentIssuer is { IsTrusted: true })
        {
            developmentIssuer.Configure(options, auth.ClockSkew);
            return;
        }

        var (authority, audiences) = ProviderOf(auth, name);
        if (audiences is null)
        {
            return;
        }

        options.Authority = authority?.AbsoluteUri;
        options.RequireHttpsMetadata = !environment.IsDevelopment();
        options.MapInboundClaims = false;
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidAudiences = [.. audiences],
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

    // The authority and audiences of the bearer scheme `name`, or no audiences when it is not one of the schemes registered here.
    private static (Uri? Authority, IList<string>? Audiences) ProviderOf(JwtAuthOptions auth, string? name)
    {
        if (name == ProviderSelection.TopLevelScheme || (name == JwtBearerDefaults.AuthenticationScheme && auth.Providers.Count == 0))
        {
            return (auth.Authority, auth.Audiences);
        }

        var provider = auth.Providers.FirstOrDefault(provider => ProviderSelection.SectionOf(provider.Key) == name).Value;
        return (provider?.Authority, provider?.Audiences);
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
