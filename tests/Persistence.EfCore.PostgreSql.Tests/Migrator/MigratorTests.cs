using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Persistence.EfCore.Migrator;
using YAF.Persistence.EfCore.PostgreSql;
using YAF.Testing;
using YAF.Testing.Integration;

namespace Persistence.EfCore.PostgreSql.Tests.Migrator;

// The migrator of AddYafPostgres connects with ConnectionStrings:<name>-migrator, creates a missing database only when its role has
// CREATEDB, and migrates under a session advisory lock (05 §9, §11; plan 0018, T33). The runtime connection string of these hosts is the
// runtime login, which may only connect: a migration that ran on it would fail.
[Trait("Category", "Docker")]
public sealed class MigratorTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Migrate_AppliesTheMigrationsAsTheMigratorRole()
    {
        var database = await postgres.CreateDatabaseWithRolesAsync($"migrator_{Guid.CreateVersion7():N}");
        await using var services = Build(database.RuntimeConnectionString, database.MigratorConnectionString);

        await services.GetRequiredService<IDatabaseMigrator<CourseContext>>().MigrateAsync(_ct);

        (await AppliedAsync(database.MigratorConnectionString)).Should().Equal(AllMigrations());
    }

    [Fact]
    public async Task Tables_AreOwnedByTheMigratorRole()
    {
        var database = await postgres.CreateDatabaseWithRolesAsync($"migrator_{Guid.CreateVersion7():N}");
        await using var services = Build(database.RuntimeConnectionString, database.MigratorConnectionString);

        await services.GetRequiredService<IDatabaseMigrator<CourseContext>>().MigrateAsync(_ct);

        (await TableOwnersAsync(database.MigratorConnectionString)).Should()
            .Equal(new NpgsqlConnectionStringBuilder(database.MigratorConnectionString).Username);
    }

    [Fact]
    public async Task Migrate_CreatesAMissingDatabase_WhenItsRoleMayCreateDatabases()
    {
        var suffix = Guid.CreateVersion7().ToString("N");
        var migrator = await CreateLoginAsync($"creator_{suffix}", $"created_{suffix}", mayCreateDatabases: true);
        var runtime = await CreateLoginAsync($"runtime_{suffix}", $"created_{suffix}", mayCreateDatabases: false);
        await using var services = Build(runtime, migrator);

        await services.GetRequiredService<IDatabaseMigrator<CourseContext>>().MigrateAsync(_ct);

        (await AppliedAsync(migrator)).Should().Equal(AllMigrations());
    }

    [Fact]
    public async Task MissingDatabase_WithoutThatRight_FailsNamingDatabaseAndRight()
    {
        var database = await postgres.CreateDatabaseWithRolesAsync($"migrator_{Guid.CreateVersion7():N}");
        var missing = $"missing_{Guid.CreateVersion7():N}";
        var migrator = new NpgsqlConnectionStringBuilder(database.MigratorConnectionString) { Database = missing }.ConnectionString;
        await using var services = Build(database.RuntimeConnectionString, migrator);

        var migrate = () => services.GetRequiredService<IDatabaseMigrator<CourseContext>>().MigrateAsync(_ct);

        (await migrate.Should().ThrowAsync<InvalidOperationException>()).WithMessage($"*'{missing}'*CREATEDB*");
    }

    [Fact]
    public async Task TwoMigratorsAtOnce_ApplyEachMigrationOnce()
    {
        var database = await postgres.CreateDatabaseWithRolesAsync($"migrator_{Guid.CreateVersion7():N}");
        await using var first = Build(database.RuntimeConnectionString, database.MigratorConnectionString);
        await using var second = Build(database.RuntimeConnectionString, database.MigratorConnectionString);

        await Task.WhenAll(
            first.GetRequiredService<IDatabaseMigrator<CourseContext>>().MigrateAsync(_ct),
            second.GetRequiredService<IDatabaseMigrator<CourseContext>>().MigrateAsync(_ct));

        (await AppliedAsync(database.MigratorConnectionString)).Should().Equal(AllMigrations());
    }

    [Fact]
    public async Task MissingMigratorConnectionString_NamesItsKey()
    {
        await using var services = Build("Host=localhost;Database=unused", migratorConnectionString: null);

        var migrate = () => services.GetRequiredService<IDatabaseMigrator<CourseContext>>().MigrateAsync(_ct);

        (await migrate.Should().ThrowAsync<InvalidOperationException>()).WithMessage("*ConnectionStrings:courses-migrator*");
    }

    // The fixture's connection strings set SSL Mode=VerifyFull, so the test lowers the migrator's to Prefer itself. The refusal comes
    // before any connection: no migration history table exists.
    [Fact]
    public async Task Migrate_OutsideDevelopmentWithoutVerifyFull_FailsNamingTheKey()
    {
        var database = await postgres.CreateDatabaseWithRolesAsync($"migrator_{Guid.CreateVersion7():N}");
        var unverified = new NpgsqlConnectionStringBuilder(database.MigratorConnectionString) { SslMode = SslMode.Prefer }.ConnectionString;
        await using var services = Build(database.RuntimeConnectionString, unverified, Environments.Production);

        var migrate = () => services.GetRequiredService<IDatabaseMigrator<CourseContext>>().MigrateAsync(_ct);

        var failure = await migrate.Should().ThrowAsync<InvalidOperationException>();
        failure.WithMessage("*ConnectionStrings:courses-migrator*VerifyFull*");
        failure.Which.Message.Should().NotContain(unverified);
        (await HistoryTableExistsAsync(database.MigratorConnectionString)).Should().BeFalse();
    }

    private static ServiceProvider Build(
        string runtimeConnectionString, string? migratorConnectionString, string environment = "Development")
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = environment });
        builder.Configuration.AddInMemoryCollection(
        [
            KeyValuePair.Create<string, string?>("ConnectionStrings:courses", runtimeConnectionString),
            KeyValuePair.Create("ConnectionStrings:courses-migrator", migratorConnectionString),
            KeyValuePair.Create<string, string?>(
                "Postgres:Roles:courses:Runtime", new NpgsqlConnectionStringBuilder(runtimeConnectionString).Username),
        ]);
        builder.Services.AddSingleton<IExecutionContextAccessor>(FakeExecutionContext.ForUser(UserId.New(), TenantId.New()));
        builder.Services.AddSingleton(new TestClock().TimeProvider);
        TestKeys.AddTo(builder);
        builder.AddYafPostgres<CourseContext>("courses");
        return builder.Services.BuildServiceProvider();
    }

    // The migrations of the test model, which dotnet ef made; the context only reads them from its assembly.
    private static string[] AllMigrations()
    {
        using var factory = new CourseContextFactory();
        using var context = factory.CreateDbContext([]);
        return [.. context.Database.GetMigrations().Order(StringComparer.Ordinal)];
    }

    private async Task<string[]> AppliedAsync(string connectionString)
    {
        using var factory = new CourseContextFactory(connectionString);
        var context = factory.CreateDbContext([]);
        await using (context.ConfigureAwait(true))
        {
            var applied = await context.Database.SqlQuery<string>($"SELECT migration_id AS \"Value\" FROM __ef_migrations_history")
                .ToListAsync(_ct).ConfigureAwait(true);
            return [.. applied.Order(StringComparer.Ordinal)];
        }
    }

    private async Task<bool> HistoryTableExistsAsync(string connectionString)
    {
        var connection = new NpgsqlConnection(connectionString);
        await using (connection.ConfigureAwait(true))
        {
            await connection.OpenAsync(_ct).ConfigureAwait(true);
            var command = new NpgsqlCommand("SELECT to_regclass('__ef_migrations_history') IS NOT NULL", connection);
            await using (command.ConfigureAwait(true))
            {
                return (bool)(await command.ExecuteScalarAsync(_ct).ConfigureAwait(true))!;
            }
        }
    }

    private async Task<List<string>> TableOwnersAsync(string connectionString)
    {
        using var factory = new CourseContextFactory(connectionString);
        var context = factory.CreateDbContext([]);
        await using (context.ConfigureAwait(true))
        {
            return await context.Database.SqlQuery<string>(
                    $"""
                    SELECT DISTINCT pg_get_userbyid(c.relowner)::text AS "Value"
                    FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
                    WHERE n.nspname = 'public' AND c.relkind IN ('r', 'p')
                    """)
                .ToListAsync(_ct).ConfigureAwait(true);
        }
    }

    // As the container's administrator, creates a login, which may create databases when asked, with a generated password, and returns its
    // connection string for a database that may not exist yet. CREATE ROLE takes no parameter: the name and password go in as settings of
    // this session, and format quotes them.
    private async Task<string> CreateLoginAsync(string role, string database, bool mayCreateDatabases)
    {
        var password = RandomNumberGenerator.GetHexString(32, lowercase: true);
        var connection = new NpgsqlConnection(postgres.ConnectionString);
        await using (connection.ConfigureAwait(true))
        {
            await connection.OpenAsync(_ct).ConfigureAwait(true);
            var settings = new NpgsqlCommand(
                "SELECT set_config('yaf_test.role', $1, false), set_config('yaf_test.password', $2, false),"
                + " set_config('yaf_test.createdb', $3, false)",
                connection);
            await using (settings.ConfigureAwait(true))
            {
                settings.Parameters.Add(new() { Value = role });
                settings.Parameters.Add(new() { Value = password });
                settings.Parameters.Add(new() { Value = mayCreateDatabases ? "true" : "false" });
                await settings.ExecuteNonQueryAsync(_ct).ConfigureAwait(true);
            }

            var create = new NpgsqlCommand(
                """
                DO $$ BEGIN
                    IF current_setting('yaf_test.createdb')::boolean THEN
                        EXECUTE format('CREATE ROLE %I LOGIN NOSUPERUSER NOBYPASSRLS CREATEDB NOCREATEROLE PASSWORD %L',
                            current_setting('yaf_test.role'), current_setting('yaf_test.password'));
                    ELSE
                        EXECUTE format('CREATE ROLE %I LOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE PASSWORD %L',
                            current_setting('yaf_test.role'), current_setting('yaf_test.password'));
                    END IF;
                END $$
                """,
                connection);
            await using (create.ConfigureAwait(true))
            {
                await create.ExecuteNonQueryAsync(_ct).ConfigureAwait(true);
            }
        }

        return new NpgsqlConnectionStringBuilder(postgres.ConnectionString) { Database = database, Username = role, Password = password }
            .ConnectionString;
    }
}
