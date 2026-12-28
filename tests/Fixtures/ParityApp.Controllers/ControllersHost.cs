using System.Reflection;
using Microsoft.AspNetCore.Mvc.Controllers;
using ParityApp;
using YAF.Http;
using YAF.Http.Controllers;

namespace ParityApp.Controllers;

// The parity application on controllers: the shared use cases and storage, the HTTP pipeline with authentication, rate limiting and CORS,
// and every route of Controllers/, each action's edge check derived from the request it sends (08 §2). The minimal APIs host (T44) maps the
// same routes.
internal sealed class ControllersHost
{
    // The one origin the CORS policy allows, so that a preflight meets the policy and not its absence (T50).
    public const string AllowedOrigin = "https://parity.example";

    private ControllersHost()
    {
    }

    public static async Task Main(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);
        builder.Configuration["Cors:AllowedOrigins:0"] ??= AllowedOrigin;
        builder.AddParityApp();
        builder.AddYafHttp(http => http.AddAuthentication().AddRateLimiting().AddCors());
        builder.Services.AddYafControllers()
            .ConfigureApplicationPartManager(static parts => parts.FeatureProviders.Add(new InternalControllers()));

        var app = builder.Build();
        app.UseYafHttp();
        app.MapControllers();
        await app.RunAsync().ConfigureAwait(false);
    }

    // MVC finds only public controllers, and CA1515 keeps an application's types internal: this adds the host's own YAF controllers.
    private sealed class InternalControllers : ControllerFeatureProvider
    {
        protected override bool IsController(TypeInfo typeInfo) =>
            typeInfo is { IsClass: true, IsAbstract: false }
            && typeInfo.Assembly == typeof(ControllersHost).Assembly
            && typeof(YafControllerBase).IsAssignableFrom(typeInfo);
    }
}
