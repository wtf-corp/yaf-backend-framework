using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Authorization;

namespace YAF.Http.Authentication;

/// <summary>
/// What a YAF service must provide before <see cref="YafHttpExtensions.UseYafHttp"/> sets up its pipeline (<c>09</c> §1 S1, S3, §3):
/// authentication, so that every request has an authenticated caller or is refused, and an <see cref="IPrivilegeSource"/>, where the app
/// keeps its grants. Without either the service does not start, and the exception names each one that is missing.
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

        if (missing.Count > 0)
        {
            throw new InvalidOperationException(
                $"UseYafHttp refuses to set up the service without its required extension points. Missing: {string.Join("; ", missing)}.");
        }
    }
}
