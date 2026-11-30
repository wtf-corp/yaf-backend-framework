using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Persistence.EfCore;
using YAF.Persistence.EfCore.PostgreSql;
using YAF.Testing;

namespace IntegrationTestApp;

// Creates the context from the registrations of AddYafPostgres, so dotnet ef builds the model the app builds.
internal sealed class TestAppContextFactory : IDesignTimeDbContextFactory<TestAppContext>, IDisposable
{
    private ServiceProvider? _services;

    public TestAppContext CreateDbContext(string[] args)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });

        // dotnet ef only builds the model and never opens this connection.
        builder.Configuration.AddInMemoryCollection(
            [KeyValuePair.Create<string, string?>("ConnectionStrings:app", "Host=localhost;Database=design_time")]);
        builder.Services.AddSingleton<IExecutionContextAccessor>(FakeExecutionContext.ForUser(UserId.New(), TenantId.New()));
        builder.Services.AddSingleton(new TestClock().TimeProvider);
        builder.AddYafPostgres<TestAppContext>("app");
        _services?.Dispose();
        _services = builder.Services.BuildServiceProvider();
        return new TestAppContext(
            _services.GetRequiredService<DbContextOptions<TestAppContext>>(), _services.GetRequiredService<IYafDbContextServices>());
    }

    public void Dispose() => _services?.Dispose();
}
