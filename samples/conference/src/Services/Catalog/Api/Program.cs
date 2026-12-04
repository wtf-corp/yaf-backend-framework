using YAF.Http;
using YAF.Http.MinimalApis;
using YAF.Samples.Conference.Catalog.Application;
using YAF.Samples.Conference.Catalog.Infrastructure;

// The Catalog service's host (08 §1): the HTTP pipeline with bearer authentication, the use cases and their storage, then every endpoint
// of this assembly. Each endpoint's access comes from the request it sends (08 §2).
#region host
var builder = WebApplication.CreateBuilder(args);
builder.AddYafHttp(http => http.AddAuthentication());
builder.AddCatalogApplication();
builder.AddCatalogInfrastructure();

var app = builder.Build();
app.UseYafHttp();
app.MapEndpoints<Program>();
app.Run();
#endregion
