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

namespace Persistence.EfCore.PostgreSql.Tests.Fixtures;

// Creates the course context from the registrations of AddYafPostgres, so dotnet ef and the tests build the model an app builds.
internal sealed class CourseContextFactory(string connectionString) : IDesignTimeDbContextFactory<CourseContext>, IDisposable
{
    private ServiceProvider? _services;

    // dotnet ef only builds the model and never opens this connection.
    public CourseContextFactory()
        : this("Host=localhost;Database=design_time")
    {
    }

    public CourseContext CreateDbContext(string[] args)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
        builder.Configuration.AddInMemoryCollection([KeyValuePair.Create<string, string?>("ConnectionStrings:courses", connectionString)]);
        builder.Services.AddSingleton<IExecutionContextAccessor>(FakeExecutionContext.ForUser(UserId.New(), TenantId.New()));
        builder.Services.AddSingleton(new TestClock().TimeProvider);
        TestKeys.AddTo(builder);
        builder.AddYafPostgres<CourseContext>("courses");
        _services?.Dispose();
        _services = builder.Services.BuildServiceProvider();
        return new CourseContext(
            _services.GetRequiredService<DbContextOptions<CourseContext>>(), _services.GetRequiredService<IYafDbContextServices>());
    }

    public void Dispose() => _services?.Dispose();
}
