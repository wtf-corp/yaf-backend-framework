using Microsoft.Extensions.Hosting;
using YAF.Application.Configuration;
using YAF.Application.Security.Protection;
using YAF.Http.Authentication;
using YAF.Http.Cors;
using YAF.Http.RateLimiting;

namespace YAF.Http;

/// <summary>
/// Adds the optional parts of YAF's HTTP side. Handed to the delegate of
/// <see cref="YafHttpExtensions.AddYafHttp(IHostApplicationBuilder, Action{YafHttpBuilder})"/>; it cannot be created otherwise.
/// </summary>
public sealed class YafHttpBuilder
{
    private const string ApiKeySection = "Auth:ApiKey";

    private readonly IHostApplicationBuilder _builder;

    internal YafHttpBuilder(IHostApplicationBuilder builder) => _builder = builder;

    /// <summary>
    /// Adds bearer authentication with JSON web tokens as the default scheme, configured by <see cref="JwtAuthOptions"/> from the section
    /// <c>Auth:Jwt</c>. Claim names are not mapped, and signature, issuer, audience, lifetime, algorithm and type are always validated. A
    /// request whose token fails any check is not authenticated. Calling it again changes nothing.
    /// It also binds <see cref="ApiKeyAuthOptions"/> to the section <c>Auth:ApiKey</c> and, when <c>Auth:ApiKey:Enabled</c> is
    /// <see langword="true"/>, requires a usable key of the <see cref="KeyPurposes.ApiKeyPepper"/> ring at startup.
    /// It installs failed-credential throttling, with or without <see cref="AddRateLimiting"/>: each refused token or API key counts against
    /// the client address, and over <see cref="RateLimitingOptions.FailedCredentials"/> (5 per minute, from the section <c>RateLimiting</c>)
    /// a request that presents a credential is answered with <c>429</c>, a <c>Retry-After</c> header and the problem document of
    /// <see cref="HttpErrors.CredentialsThrottled"/> before the credential is checked.
    /// </summary>
    /// <remarks>
    /// The settings that choose the schemes, <c>Auth:Jwt:Authority</c>, <c>Auth:Jwt:Audiences</c>, <c>Auth:Jwt:Providers</c>,
    /// <c>Authentication:Schemes:Bearer:SigningKeys</c> (the development issuer's key) and <c>Auth:ApiKey:Enabled</c>, are read from the
    /// builder's configuration when this method runs, so they must be there before it is called. When <c>Auth:ApiKey:Enabled</c>, the
    /// names of the providers under <c>Auth:Jwt:Providers</c> or whether a key is configured under
    /// <c>Authentication:Schemes:Bearer:SigningKeys</c> differ at startup from what was read, or, with providers, a trusted development
    /// issuer or API keys, <c>Auth:Jwt:Authority</c> or <c>Auth:Jwt:Audiences</c> is set at startup and was not when this method ran, or
    /// the other way round, because a value was supplied later (for example by
    /// <c>ConfigureAppConfiguration</c> of a test host), <see cref="YafHttpExtensions.UseYafHttp"/> fails the start naming the key.
    /// </remarks>
    /// <example>
    /// <code language="csharp">
    /// builder.AddYafHttp(http => http.AddAuthentication());
    /// </code>
    /// </example>
    /// <returns>The same builder, for chaining.</returns>
    public YafHttpBuilder AddAuthentication()
    {
        var registration = JwtBearerSetup.Register(_builder);
        _builder.Services.AddYafOptions<ApiKeyAuthOptions>(ApiKeySection);
        FailedCredentialThrottle.Register(_builder.Services);
        if (registration.ApiKeys)
        {
            _builder.Services.AddYafKeyPurpose(KeyPurposes.ApiKeyPepper);
        }

        return this;
    }

    /// <summary>
    /// Allows cross-origin calls from the origins of <see cref="YafCorsOptions"/>, bound from the section <c>Cors</c>, with any method and
    /// header and never with credentials. No origin is allowed until one is listed in <c>Cors:AllowedOrigins</c>; a call or preflight from
    /// any other origin gets no CORS header. <see cref="YafHttpExtensions.UseYafHttp"/> answers a preflight before authentication. Calling it
    /// again changes nothing. Without it a preflight gets no CORS header.
    /// </summary>
    /// <remarks>
    /// <c>*</c> in <c>Cors:AllowedOrigins</c> allows every origin in Development and fails startup in any other environment, with an
    /// <see cref="Microsoft.Extensions.Options.OptionsValidationException"/> naming the key (<c>08</c> §7 item 6).
    /// </remarks>
    /// <example>
    /// <code language="csharp">
    /// builder.AddYafHttp(http => http.AddAuthentication().AddCors());
    /// </code>
    /// </example>
    /// <returns>The same builder, for chaining.</returns>
    public YafHttpBuilder AddCors()
    {
        CorsSetup.Register(_builder);
        return this;
    }

    /// <summary>
    /// Limits the requests of each caller with the limits of <see cref="RateLimitingOptions"/>, bound from the section <c>RateLimiting</c>:
    /// an authenticated caller by its id (<see cref="RateLimitingOptions.PerPrincipal"/>, 300 per minute), an anonymous one by its client
    /// address (<see cref="RateLimitingOptions.PerAddress"/>, 60 per minute); requests without a remote address share one limit. An
    /// endpoint can ask for the policy <see cref="YafRateLimitPolicies.PerTenant"/> with <c>RequireRateLimiting</c>, which limits its tenant
    /// as well, and can skip every limit with <c>DisableRateLimiting()</c>. A request over a limit is answered with <c>429</c>, a
    /// <c>Retry-After</c> header in whole seconds and the problem document of <see cref="HttpErrors.RateLimited"/>.
    /// <see cref="YafHttpExtensions.UseYafHttp"/> installs the limiter after the execution context and before authorization. Calling it
    /// again changes nothing. Without it no request is limited.
    /// </summary>
    /// <remarks>
    /// The counters are in memory, per instance. The limits are reloadable; a reload that unsets
    /// <c>RateLimiting:PerTenant:PermitsPerMinute</c> keeps the limit read at startup. An endpoint that asks for <see cref="YafRateLimitPolicies.PerTenant"/> while
    /// <c>RateLimiting:PerTenant:PermitsPerMinute</c> is not set fails startup with an <see cref="System.InvalidOperationException"/> naming
    /// the key and the endpoints; a limit below 1 fails it with an <see cref="Microsoft.Extensions.Options.OptionsValidationException"/>.
    /// </remarks>
    /// <example>
    /// <code language="csharp">
    /// builder.AddYafHttp(http => http.AddAuthentication().AddRateLimiting());
    /// </code>
    /// </example>
    /// <returns>The same builder, for chaining.</returns>
    public YafHttpBuilder AddRateLimiting()
    {
        RateLimitingSetup.Register(_builder);
        return this;
    }
}
