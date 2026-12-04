using IntegrationTestApp;
using IntegrationTestApp.Authorization;
using YAF.Application;
using YAF.Application.Input;
using YAF.Application.Pipeline;
using YAF.Http;
using YAF.Http.MinimalApis;
using YAF.Persistence.EfCore.PostgreSql;

// The smallest app with a YAF context: its own clock, the context on PostgreSQL over ConnectionStrings:app, bearer authentication, and
// one endpoint per kind of authorization, mapped from the IEndpoint types of this assembly. The input guard is added by name, just after
// the exception boundary (04 §3), until it is a default (plan 0018, T77).
var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddYafApplication(app => app
    .AddHandlersFrom<TestAppContext>()
    .AddCapabilities<TestAppCapabilities>()
    .UsePipeline(pipeline => pipeline
        .UseDefaults()
        .ForCommands(c => c.InsertBefore(typeof(ValidationMiddleware<,>), typeof(InputGuardMiddleware<,>)))));
builder.AddYafPostgres<TestAppContext>("app");
builder.AddYafHttp(http => http.AddAuthentication());

var app = builder.Build();
app.UseYafHttp();
app.MapEndpoints<Program>();
app.Run();
