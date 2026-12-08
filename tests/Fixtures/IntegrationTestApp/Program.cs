using IntegrationTestApp;
using IntegrationTestApp.Authorization;
using YAF.Application;
using YAF.Http;
using YAF.Http.Authentication;
using YAF.Http.MinimalApis;
using YAF.Persistence.EfCore.PostgreSql;

// The smallest app with a YAF context: its own clock, the context on PostgreSQL over ConnectionStrings:app, bearer authentication, API
// keys from its own store, and one endpoint per kind of authorization, mapped from the IEndpoint types of this assembly.
var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSingleton(TimeProvider.System);

// API keys are on unless the configuration turns them off, as TestAppApiKeyAttacks does for the case of a disabled scheme.
builder.Configuration["Auth:ApiKey:Enabled"] ??= "true";
builder.Services.AddSingleton<TestApiKeyStore>();
builder.Services.AddSingleton<IApiKeyStore>(provider => provider.GetRequiredService<TestApiKeyStore>());
builder.Services.AddYafApplication(app => app
    .AddHandlersFrom<TestAppContext>()
    .AddCapabilities<TestAppCapabilities>()
    .UsePipeline(pipeline => pipeline.UseDefaults()));
builder.AddYafPostgres<TestAppContext>("app");
builder.AddYafHttp(http => http.AddAuthentication());

var app = builder.Build();
app.UseYafHttp();
app.MapEndpoints<Program>();
app.Run();
