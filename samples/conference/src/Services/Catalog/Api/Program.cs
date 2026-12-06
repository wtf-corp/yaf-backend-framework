using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using YAF.Application.Configuration;
using YAF.Http;
using YAF.Http.MinimalApis;
using YAF.Infrastructure.Health;
using YAF.Samples.Conference.Catalog.Application;
using YAF.Samples.Conference.Catalog.Infrastructure;

// The Catalog service's host (08 §1): the HTTP pipeline with bearer authentication, the use cases and their storage, then every endpoint
// of this assembly. Each endpoint's access comes from the request it sends (08 §2). With --yaf-check it checks its configuration and
// exits with the result, 0 or 1, without starting (10 §3). The three health endpoints are anonymous (08 §4) and each runs the checks of
// its tag (12 §6); the default writer answers with the status alone, in every environment.
#region host
var builder = WebApplication.CreateBuilder(args);
builder.AddYafHttp(http => http.AddAuthentication());
builder.AddCatalogApplication();
builder.AddCatalogInfrastructure();

var app = builder.Build();
if (args.Contains("--yaf-check"))
{
    return await app.RunYafChecksAndExitAsync().ConfigureAwait(false);
}

app.UseYafHttp();
app.MapEndpoints<Program>();
foreach (var tag in (string[])[YafHealthTags.Live, YafHealthTags.Ready, YafHealthTags.Startup])
{
    app.MapHealthChecks($"/health/{tag}", new HealthCheckOptions { Predicate = check => check.Tags.Contains(tag) }).AllowAnonymous();
}

await app.RunAsync().ConfigureAwait(false);
return 0;
#endregion
