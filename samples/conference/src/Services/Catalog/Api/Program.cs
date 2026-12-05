using YAF.Application.Configuration;
using YAF.Http;
using YAF.Http.MinimalApis;
using YAF.Samples.Conference.Catalog.Application;
using YAF.Samples.Conference.Catalog.Infrastructure;

// The Catalog service's host (08 §1): the HTTP pipeline with bearer authentication, the use cases and their storage, then every endpoint
// of this assembly. Each endpoint's access comes from the request it sends (08 §2). With --yaf-check it checks its configuration and
// exits with the result, 0 or 1, without starting (10 §3).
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
await app.RunAsync().ConfigureAwait(false);
return 0;
#endregion
