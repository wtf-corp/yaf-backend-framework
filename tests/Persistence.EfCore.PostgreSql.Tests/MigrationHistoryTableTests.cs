using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Persistence.EfCore;
using YAF.Persistence.EfCore.PostgreSql;
using YAF.Testing;

namespace Persistence.EfCore.PostgreSql.Tests;

// EF Core takes the history table's name from the options for every statement but the CREATE TABLE, which it builds from the history
// model that YAF's snake_case convention renames (specs/0013-thin-slice/research.md §13). The host is built over a connection string
// that is never opened: the history repository builds its scripts without a database.
public sealed class MigrationHistoryTableTests
{
    private const string Unopened = "Host=localhost;Database=unused";

    [Fact]
    public void Scripts_ContextRegisteredWithAddYafPostgres_NameTheSnakeCaseTable()
    {
        using var host = Build();
        using var scope = host.Services.CreateScope();
        var services = scope.ServiceProvider;
        using var context = new NoteContext(
            services.GetRequiredService<DbContextOptions<NoteContext>>(), services.GetRequiredService<IYafDbContextServices>());
        var history = context.GetService<IHistoryRepository>();

        var create = history.GetCreateIfNotExistsScript();
        var insert = history.GetInsertScript(new HistoryRow("20261130000000_Initial", "11.0.0"));

        create.Should().Contain("to_regclass('__ef_migrations_history')").And.Contain("CREATE TABLE IF NOT EXISTS __ef_migrations_history (")
            .And.Contain("migration_id").And.Contain("product_version").And.NotContain("__EFMigrationsHistory");
        insert.Should().Contain("INSERT INTO __ef_migrations_history (migration_id, product_version)").And.NotContain("__EFMigrationsHistory");
    }

    private static IHost Build()
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
        builder.Configuration.AddInMemoryCollection([KeyValuePair.Create<string, string?>("ConnectionStrings:notes", Unopened)]);
        builder.Services.AddSingleton<IExecutionContextAccessor>(FakeExecutionContext.ForUser(UserId.New(), TenantId.New()));
        builder.Services.AddSingleton(new TestClock().TimeProvider);
        builder.AddYafPostgres<NoteContext>("notes");
        return builder.Build();
    }

    private sealed class NoteContext(DbContextOptions<NoteContext> options, IYafDbContextServices services) : YafDbContext(options, services)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.ApplyYafModel(this);
    }
}
