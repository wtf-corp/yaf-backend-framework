using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Persistence.EfCore.Migrator;
using YAF.Persistence.EfCore.PostgreSql;
using YAF.Testing;
using YAF.Testing.Integration;

namespace Persistence.EfCore.PostgreSql.Tests.Fixtures;

// The fixtures' databases get their schema and the runtime role's grants from the migrator of AddYafPostgres, as a service's do (05 §9;
// plan 0018, T34).
internal static class MigratedDatabase
{
    // Creates a database with the two logins and migrates it with the migrator, which grants the runtime role.
    public static async Task<YafTestDatabase> CreateAsync(YafPostgreSqlFixture postgres, string name, CancellationToken ct)
    {
        var database = await postgres.CreateDatabaseWithRolesAsync(name).ConfigureAwait(true);
        var services = Services(database, database.RuntimeRole);
        await using (services.ConfigureAwait(true))
        {
            await services.GetRequiredService<IDatabaseMigrator<CourseContext>>().MigrateAsync(ct).ConfigureAwait(true);
        }

        return database;
    }

    // The services of AddYafPostgres for the course context on the database's two logins, with Postgres:Roles:courses:Runtime set to the
    // runtime role unless it is null.
    public static ServiceProvider Services(YafTestDatabase database, string? runtimeRole)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
        builder.Configuration.AddInMemoryCollection(
        [
            KeyValuePair.Create<string, string?>("ConnectionStrings:courses", database.RuntimeConnectionString),
            KeyValuePair.Create<string, string?>("ConnectionStrings:courses-migrator", database.MigratorConnectionString),
            KeyValuePair.Create("Postgres:Roles:courses:Runtime", runtimeRole),
        ]);
        builder.Services.AddSingleton<IExecutionContextAccessor>(FakeExecutionContext.ForUser(UserId.New(), TenantId.New()));
        builder.Services.AddSingleton(new TestClock().TimeProvider);
        TestKeys.AddTo(builder);
        builder.AddYafPostgres<CourseContext>("courses");
        return builder.Services.BuildServiceProvider();
    }
}
