using IntegrationTestApp;
using IntegrationTestApp.Authorization;
using IntegrationTestApp.Notes;
using YAF.Application;
using YAF.Http;
using YAF.Http.Authentication;
using YAF.Http.MinimalApis;
using YAF.Infrastructure.Jobs;
using YAF.Infrastructure.Messaging;
using YAF.Persistence.EfCore.Jobs;
using YAF.Persistence.EfCore.Messaging;
using YAF.Persistence.EfCore.PostgreSql;
using YAF.Persistence.EfCore.Processes;
using YAF.Persistence.EfCore.Workers;

// The smallest app with a YAF context: its own clock, the context on PostgreSQL over ConnectionStrings:app, an outbox, an inbox, a
// consumer and background work, bearer authentication, API keys from its own store, CORS with no origin listed, and one endpoint per kind
// of authorization, mapped from the IEndpoint types of this assembly.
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
builder.Services.AddScoped<INoteRepository, NoteRepository>();

// Outbox and inbox in the app's context, and a consumer of the app's own events: the topic is testapp.notes.events. The app chooses the
// in-memory transport until the factory does (plan 0027, T42).
builder.Configuration["Messaging:App"] ??= "testapp";
builder.Configuration["Messaging:Service"] ??= "notes";
builder.Configuration["Messaging:Transport"] ??= "InMemory";
builder.AddYafMessaging(messaging => messaging
    .UseOutbox<TestAppContext>()
    .UseInbox<TestAppContext>()
    .PublishEventsFrom(typeof(Program).Assembly)
    .AddHandlersFrom<Program>()
    .UseTransportFromConfiguration());

// Background work in the app's context: the job runners and the cron trigger, the state of process managers, and the lease row as the lock
// of singleton workers (plan 0032, T58 and T63). The app registers no worker: a running one writes its lease while the cross-tenant suite
// compares the app's tables (#1838), so SingletonWorkerAcceptanceTests adds CountingWorker to its own hosts.
builder.AddYafJobs(jobs => jobs
    .UseJobs<TestAppContext>()
    .UseProcessState<TestAppContext>()
    .AddHandlersFrom<Program>());
builder.Services.AddYafLeaseLock<TestAppContext>();
builder.AddYafHttp(http => http.AddAuthentication().AddCors());

var app = builder.Build();
app.UseYafHttp();
app.MapEndpoints<Program>();
app.Run();
