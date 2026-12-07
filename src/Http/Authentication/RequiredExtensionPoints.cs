using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using YAF.Application.Authorization;
using YAF.Application.Security.Protection;

namespace YAF.Http.Authentication;

/// <summary>
/// What a YAF service must provide before <see cref="YafHttpExtensions.UseYafHttp"/> sets up its pipeline (<c>09</c> §1 S1, S3, §3):
/// authentication, so that every request has an authenticated caller or is refused, and an <see cref="IPrivilegeSource"/>, where the app
/// keeps its grants; and, when API keys are enabled (<see cref="ApiKeyAuthOptions.Enabled"/>), an <see cref="IApiKeyStore"/> and an
/// <see cref="IKeyRing"/>. Without any of them the service does not start, and the exception names each one that is missing.
/// </summary>
internal static class RequiredExtensionPoints
{
    /// <summary>Throws an <see cref="InvalidOperationException"/> naming what <paramref name="services"/> lacks.</summary>
    public static void Check(IServiceProvider services)
    {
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
}
