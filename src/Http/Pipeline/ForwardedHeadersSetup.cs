using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using IPNetwork = System.Net.IPNetwork;

namespace YAF.Http.Pipeline;

// 08 §6 row Forwarded headers: X-Forwarded-For and X-Forwarded-Proto are taken only from Http:TrustedProxies and Http:TrustedNetworks.
internal static class ForwardedHeadersSetup
{
    public static bool IsAddress(string? value) => IPAddress.TryParse(value, out _);

    public static bool IsNetwork(string? value) => IPNetwork.TryParse(value, out _);

    // Built when the pipeline is, from the validated options and not from the app's ForwardedHeadersOptions. The platform's defaults trust
    // loopback, and with both lists empty its middleware trusts every sender, so with nothing configured no middleware is installed at all.
    public static void Use(IApplicationBuilder app) => app.Use(next =>
    {
        var http = app.ApplicationServices.GetRequiredService<IOptions<HttpOptions>>().Value;
        if (http.TrustedProxies.Count == 0 && http.TrustedNetworks.Count == 0)
        {
            return next;
        }

        var options = new ForwardedHeadersOptions { ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto };
        options.KnownProxies.Clear();
        options.KnownIPNetworks.Clear();
        foreach (var proxy in http.TrustedProxies)
        {
            options.KnownProxies.Add(IPAddress.Parse(proxy));
        }

        foreach (var network in http.TrustedNetworks)
        {
            options.KnownIPNetworks.Add(IPNetwork.Parse(network));
        }

        var middleware = new ForwardedHeadersMiddleware(next, app.ApplicationServices.GetRequiredService<ILoggerFactory>(), Options.Create(options));
        return middleware.Invoke;
    });
}
