using Microsoft.Extensions.Hosting;
using YAF.Application.Configuration;
using YAF.Application.Security.Protection;
using YAF.Http.Authentication;
using YAF.Http.Cors;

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
}
