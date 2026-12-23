using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.HttpsPolicy;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace YAF.Http.Pipeline;

// 08 §6 row HSTS: outside Development, HTTPS responses carry HSTS of one year with subdomains and HTTP requests are redirected to HTTPS.
internal static class TransportSecuritySetup
{
    // The HSTS options are built here and not taken from the app's HstsOptions, so that nothing configured shortens the age. The platform's
    // excluded hosts (localhost, 127.0.0.1, [::1]) stay. The redirect takes its port from the platform's settings, such as HTTPS_PORT or the
    // server's HTTPS address; with none it redirects nothing (ASP.NET Core 11.0.1).
    public static void Use(IApplicationBuilder app)
    {
        if (app.ApplicationServices.GetRequiredService<IHostEnvironment>().IsDevelopment())
        {
            return;
        }

        var hsts = new HstsOptions { MaxAge = TimeSpan.FromDays(365), IncludeSubDomains = true };
        var loggers = app.ApplicationServices.GetRequiredService<ILoggerFactory>();
        app.Use(next => new HstsMiddleware(next, Options.Create(hsts), loggers).Invoke);
        app.UseHttpsRedirection();
    }
}
