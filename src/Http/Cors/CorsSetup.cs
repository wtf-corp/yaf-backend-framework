using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Cors.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using YAF.Application.Configuration;

namespace YAF.Http.Cors;

// 08 §6 row CORS: one default policy from Cors:AllowedOrigins; no origin until listed, * outside Development fails the start (08 §7 item 6),
// * next to another entry fails it everywhere (plan 0041, Q4), and credentials are never allowed. Any method and header of a
// listed origin is allowed: the origin is what the policy decides on.
internal static class CorsSetup
{
    private const string Section = "Cors";

    private const string AnyOrigin = "*";

    public static void Register(IHostApplicationBuilder builder)
    {
        if (builder.Services.Any(static service => service.ServiceType == typeof(Added)))
        {
            return;
        }

        builder.Services.AddSingleton(new Added());
        builder.Services.AddYafOptions<YafCorsOptions>(Section)
            .Validate<IHostEnvironment>(static (options, environment) => environment.IsDevelopment() || !options.AllowedOrigins.Contains(AnyOrigin),
                $"{Section}:AllowedOrigins must list the origins; {AnyOrigin} is allowed in Development only.")
            .Validate(static options => options.AllowedOrigins.Count <= 1 || !options.AllowedOrigins.Contains(AnyOrigin),
                $"{Section}:AllowedOrigins: {AnyOrigin} must be the only entry; remove it or the other entries.");
        builder.Services.AddCors();
        builder.Services.AddOptions<CorsOptions>().Configure<IOptions<YafCorsOptions>>(static (cors, options) =>
            cors.AddDefaultPolicy(policy => policy.WithOrigins([.. options.Value.AllowedOrigins]).AllowAnyMethod().AllowAnyHeader().DisallowCredentials()));
    }

    // Without AddCors no CORS step is installed, so that a preflight gets no CORS header.
    public static void Use(IApplicationBuilder app)
    {
        if (app.ApplicationServices.GetService(typeof(Added)) is not null)
        {
            app.UseCors();
        }
    }

    // Records that AddCors has run, so that a second call changes nothing and UseYafHttp installs the step.
    private sealed class Added;
}

// The generated validator that AddYafOptions requires: each entry is an origin or *. The rules on * are the hand-written checks
// in CorsSetup.Register: one needs the environment, the other the whole list.
[OptionsValidator]
internal sealed partial class YafCorsOptionsValidator : IValidateOptions<YafCorsOptions>;

// The annotation of YafCorsOptions.AllowedOrigins: an entry the platform would never match, such as one with a path or a trailing slash,
// fails the start instead of allowing nothing in silence. The message names the key, never the value.
[AttributeUsage(AttributeTargets.Property)]
internal sealed class OriginsAttribute()
    : ValidationAttribute("Cors:AllowedOrigins: origins such as https://app.example.com, or *.")
{
    public override bool IsValid(object? value) => value is IEnumerable<string> origins && origins.All(IsOrigin);

    private static bool IsOrigin(string origin) =>
        origin == "*" || (Uri.TryCreate(origin, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
            && string.Equals(origin, uri.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase));
}
