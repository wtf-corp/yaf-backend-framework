using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Persistence.EfCore;
using YAF.Persistence.EfCore.PostgreSql;
using YAF.Testing;

namespace ParityApp;

// Creates the context from the registrations of AddYafPostgres, so dotnet ef builds the model both hosts build.
internal sealed class ParityContextFactory : IDesignTimeDbContextFactory<ParityContext>, IDisposable
{
    private ServiceProvider? _services;

    public ParityContext CreateDbContext(string[] args)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });

        // dotnet ef only builds the model and never opens this connection.
        builder.Configuration.AddInMemoryCollection(
            [KeyValuePair.Create<string, string?>($"ConnectionStrings:{ParityServices.ConnectionName}", "Host=localhost;Database=design_time")]);
        builder.Services.AddSingleton<IExecutionContextAccessor>(FakeExecutionContext.ForUser(UserId.New(), TenantId.New()));
        builder.Services.AddSingleton(new TestClock().TimeProvider);
        builder.AddYafPostgres<ParityContext>(ParityServices.ConnectionName);
        _services?.Dispose();
        _services = builder.Services.BuildServiceProvider();
        return new ParityContext(
            _services.GetRequiredService<DbContextOptions<ParityContext>>(), _services.GetRequiredService<IYafDbContextServices>());
    }

    public void Dispose() => _services?.Dispose();
}
