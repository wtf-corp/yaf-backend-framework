using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using YAF.Application.Authorization;
using YAF.Application.Security.Protection;

namespace YAF.Http.Authentication;

/// <summary>
/// What a YAF service must provide before <see cref="YafHttpExtensions.UseYafHttp"/> sets up its pipeline (<c>09</c> §1 S1, S3, §3):
/// authentication, so that every request has an authenticated caller or is refused, and an <see cref="IPrivilegeSource"/>, where the app
/// keeps its grants; and, when API keys are enabled (<see cref="ApiKeyAuthOptions.Enabled"/>), an <see cref="IApiKeyStore"/> and an
/// <see cref="IKeyRing"/>. Without any of them the service does not start, and the exception names each one that is missing. Nor does it
/// start when the settings that chose the authentication schemes (<see cref="AuthenticationRegistration"/>) changed since.
/// </summary>
internal static class RequiredExtensionPoints
{
    /// <summary>Throws an <see cref="InvalidOperationException"/> naming what <paramref name="services"/> lacks.</summary>
    public static void Check(IServiceProvider services)
    {
        CheckSettingsUnchanged(services);

        var registered = services.GetService<IServiceProviderIsService>();
        List<string> missing = [];
        if (registered?.IsService(typeof(ExecutionContextMiddleware)) != true)
        {
            missing.Add("authentication: call builder.AddYafHttp(http => http.AddAuthentication())");
        }

        if (registered?.IsService(typeof(IPrivilegeSource)) != true)
        {
            missing.Add($"an {nameof(IPrivilegeSource)}: register the app's implementation of {typeof(IPrivilegeSource).FullName}");
        }

        if (services.GetService<IOptions<ApiKeyAuthOptions>>()?.Value.Enabled == true)
        {
            if (registered?.IsService(typeof(IApiKeyStore)) != true)
            {
                missing.Add($"an {nameof(IApiKeyStore)}, as Auth:ApiKey:Enabled is true: register the app's implementation of {typeof(IApiKeyStore).FullName}");
            }

            if (registered?.IsService(typeof(IKeyRing)) != true)
            {
                missing.Add($"an {nameof(IKeyRing)}, as Auth:ApiKey:Enabled is true: call services.AddYafEncryption() of YAF.Infrastructure");
            }
        }

        if (missing.Count > 0)
        {
            throw new InvalidOperationException(
                $"UseYafHttp refuses to set up the service without its required extension points. Missing: {string.Join("; ", missing)}.");
        }
    }

    // A value supplied after AddAuthentication read the builder's configuration is in the options but not in the schemes.
    private static void CheckSettingsUnchanged(IServiceProvider services)
    {
        if (services.GetService<AuthenticationRegistration>() is not { } registration)
        {
            return;
        }

        // Read as JwtBearerSetup read it, not through the options, whose validation the host's start runs and reports with every failure.
        var configuration = services.GetRequiredService<IConfiguration>();
        List<string> changed = [];
        if (registration.TopLevel is { } topLevel && JwtBearerSetup.TopLevelSet(configuration) != topLevel)
        {
            changed.Add("Auth:Jwt:Authority or Auth:Jwt:Audiences");
        }

        // Each provider has a scheme of its own, and any provider makes Bearer a policy scheme; names compare as configuration keys do.
        if (!JwtBearerSetup.ProviderNames(configuration).ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(registration.Providers))
        {
            changed.Add("Auth:Jwt:Providers");
        }

        // Whether a key is configured, not whether it is trusted: a key supplied late outside Development fails here, as it would anyway.
        if ((DevelopmentIssuer.Read(configuration, services.GetRequiredService<IHostEnvironment>()) is not null) != registration.DevelopmentIssuer)
        {
            changed.Add("Authentication:Schemes:Bearer:SigningKeys");
        }

        if (services.GetRequiredService<IOptions<ApiKeyAuthOptions>>().Value.Enabled != registration.ApiKeys)
        {
            changed.Add("Auth:ApiKey:Enabled");
        }

        if (changed.Count > 0)
        {
            throw new InvalidOperationException(
                $"UseYafHttp refuses to set up the service: settings changed after AddAuthentication read them to choose the authentication schemes: {string.Join("; ", changed)}. "
                + "Set them in the builder's configuration before AddAuthentication.");
        }
    }
}
