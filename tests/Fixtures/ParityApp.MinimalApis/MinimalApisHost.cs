using ParityApp;
using YAF.Http;
using YAF.Http.MinimalApis;

namespace ParityApp.MinimalApis;

// The parity application on minimal APIs: the shared use cases and storage, the HTTP pipeline with authentication, rate limiting and CORS,
// and every route of Endpoints/, each mapped by the request it sends (08 §2). The controllers host (T45) maps the same routes.
internal sealed class MinimalApisHost
{
    // The one origin the CORS policy allows, so that a preflight meets the policy and not its absence (T50).
    public const string AllowedOrigin = "https://parity.example";

    private MinimalApisHost()
    {
    }

    public static async Task Main(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);
        builder.Configuration["Cors:AllowedOrigins:0"] ??= AllowedOrigin;
        builder.AddParityApp();
        builder.AddYafHttp(http => http.AddAuthentication().AddRateLimiting().AddCors());

        var app = builder.Build();
        app.UseYafHttp();
        app.MapEndpoints<MinimalApisHost>();
        await app.RunAsync().ConfigureAwait(false);
    }
}
