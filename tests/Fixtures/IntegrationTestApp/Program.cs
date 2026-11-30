using IntegrationTestApp;
using YAF.Persistence.EfCore.PostgreSql;

// The smallest app with a YAF context: its own clock, and the context on PostgreSQL over ConnectionStrings:app.
var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSingleton(TimeProvider.System);
builder.AddYafPostgres<TestAppContext>("app");
builder.Build().Run();
