using YAF.Http;
using YAF.Http.MinimalApis;
using YAF.Samples.Conference.Catalog.Application;
using YAF.Samples.Conference.Catalog.Infrastructure;

// The Catalog service's host (08 §1): the HTTP pipeline, the use cases and their storage, then every endpoint of this assembly.
#region host
var builder = WebApplication.CreateBuilder(args);
builder.AddYafHttp();
builder.AddCatalogApplication();
builder.AddCatalogInfrastructure();

var app = builder.Build();
app.UseYafHttp();
app.MapEndpoints<Program>();
app.Run();
#endregion
