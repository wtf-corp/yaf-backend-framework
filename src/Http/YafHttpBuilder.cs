using Microsoft.Extensions.Hosting;
using YAF.Http.Authentication;

namespace YAF.Http;

/// <summary>
/// Adds the optional parts of YAF's HTTP side. Handed to the delegate of
/// <see cref="YafHttpExtensions.AddYafHttp(IHostApplicationBuilder, Action{YafHttpBuilder})"/>; it cannot be created otherwise.
/// </summary>
public sealed class YafHttpBuilder
{
    private readonly IHostApplicationBuilder _builder;

    internal YafHttpBuilder(IHostApplicationBuilder builder) => _builder = builder;

    /// <summary>
    /// Adds bearer authentication with JSON web tokens as the default scheme, configured by <see cref="JwtAuthOptions"/> from the section
    /// <c>Auth:Jwt</c>. Claim names are not mapped, and signature, issuer, audience, lifetime, algorithm and type are always validated. A
    /// request whose token fails any check is not authenticated. Calling it again changes nothing.
    /// </summary>
    /// <example>
    /// <code language="csharp">
    /// builder.AddYafHttp(http => http.AddAuthentication());
    /// </code>
    /// </example>
    /// <returns>The same builder, for chaining.</returns>
    public YafHttpBuilder AddAuthentication()
    {
        JwtBearerSetup.Register(_builder);
        return this;
    }
}
