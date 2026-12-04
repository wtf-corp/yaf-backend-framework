using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using YAF.Persistence.EfCore.Migrator;
using YAF.Persistence.EfCore.PostgreSql.Tenancy;
using YAF.Testing;
using YAF.Testing.Integration;

namespace Persistence.EfCore.PostgreSql.Tests.Migrator;

// After granting, the migrator refuses to finish when the runtime role could get past row-level security, or a tenant-owned table of the
// model is not under it, and names the role or the table (05 §4 item 3, §9; 09 §1 S3, S5; plan 0018, T75).
[Trait("Category", "Docker")]
[Control("S5")]
public sealed class IsolationCheckTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    [Fact]
    public async Task RuntimeRole_Superuser_FailsTheMigrator()
    {
        var database = await postgres.CreateDatabaseWithRolesAsync($"isolation_{Guid.CreateVersion7():N}");
        var superuser = new NpgsqlConnectionStringBuilder(postgres.ConnectionString).Username!;

        var migrate = () => MigrateAsync(database, superuser);

        (await migrate.Should().ThrowAsync<InvalidOperationException>()).WithMessage($"*'{superuser}'*superuser*");
    }

    [Fact]
    public async Task RuntimeRole_WithBypass_FailsTheMigrator()
    {
        var database = await postgres.CreateDatabaseWithRolesAsync($"isolation_{Guid.CreateVersion7():N}");
        await AsAdministratorAsync(
            database,
            connection => new(
                "DO $$ BEGIN EXECUTE format('ALTER ROLE %I BYPASSRLS', current_setting('yaf_test.role')); END $$", connection));

        var migrate = () => MigrateAsync(database, database.RuntimeRole);

        (await migrate.Should().ThrowAsync<InvalidOperationException>()).WithMessage($"*'{database.RuntimeRole}'*BYPASSRLS*");
    }

    // In a schema outside the model, which the migrator does not grant on.
    [Fact]
    public async Task RuntimeRole_OwningATable_FailsTheMigrator()
    {
        var database = await postgres.CreateDatabaseWithRolesAsync($"isolation_{Guid.CreateVersion7():N}");
        await AsAdministratorAsync(
            database,
            connection => new(
                """
                DO $$ BEGIN
                    CREATE SCHEMA elsewhere;
                    CREATE TABLE elsewhere.owned (id integer);
                    EXECUTE format('ALTER TABLE elsewhere.owned OWNER TO %I', current_setting('yaf_test.role'));
                END $$
                """,
                connection));

        var migrate = () => MigrateAsync(database, database.RuntimeRole);

        (await migrate.Should().ThrowAsync<InvalidOperationException>()).WithMessage($"*'{database.RuntimeRole}'*owned*");
    }

    // Called directly: in the migrator, granting fails first on a missing role, and the check must not rely on that order (plan 0019, T8).
    [Fact]
    public async Task RuntimeRole_Missing_FailsTheCheck()
    {
        var database = await postgres.CreateDatabaseWithRolesAsync($"isolation_{Guid.CreateVersion7():N}");
        var missing = $"missing_{Guid.CreateVersion7():N}";
        using var factory = new CourseContextFactory(database.MigratorConnectionString);
        var context = factory.CreateDbContext([]);
        await using (context.ConfigureAwait(true))
        {
            var connection = new NpgsqlConnection(database.MigratorConnectionString);
            await using (connection.ConfigureAwait(true))
            {
                await connection.OpenAsync(_ct).ConfigureAwait(true);

                var check = async () => await IsolationCheck.CheckAsync(connection, context.Model, missing, _ct).ConfigureAwait(true);

                (await check.Should().ThrowAsync<InvalidOperationException>()).WithMessage($"*'{missing}'*does not exist*");
            }
        }
    }

    [Fact]
    public async Task TenantTableWithoutPolicy_FailsNamingTheTable()
    {
        var database = await MigratedDatabase.CreateAsync(postgres, $"isolation_{Guid.CreateVersion7():N}", _ct);
        await AsMigratorAsync(database, connection => new("DROP POLICY yaf_tenant ON lessons", connection));

        var migrate = () => MigrateAsync(database, database.RuntimeRole);

        (await migrate.Should().ThrowAsync<InvalidOperationException>()).WithMessage("*'public.lessons'*yaf_tenant*");
    }

    [Fact]
    public async Task TenantTableWithoutForce_FailsNamingTheTable()
    {
        var database = await MigratedDatabase.CreateAsync(postgres, $"isolation_{Guid.CreateVersion7():N}", _ct);
        await AsMigratorAsync(database, connection => new("ALTER TABLE courses NO FORCE ROW LEVEL SECURITY", connection));

        var migrate = () => MigrateAsync(database, database.RuntimeRole);

        (await migrate.Should().ThrowAsync<InvalidOperationException>()).WithMessage("*'public.courses'*forced*");
    }

    [Fact]
    public async Task IsolatedDatabase_Passes()
    {
        var database = await postgres.CreateDatabaseWithRolesAsync($"isolation_{Guid.CreateVersion7():N}");

        var migrate = () => MigrateAsync(database, database.RuntimeRole);

        await migrate.Should().NotThrowAsync();
    }

    private async Task MigrateAsync(YafTestDatabase database, string runtimeRole)
    {
        var services = MigratedDatabase.Services(database, runtimeRole);
        await using (services.ConfigureAwait(true))
        {
            await services.GetRequiredService<IDatabaseMigrator<CourseContext>>().MigrateAsync(_ct).ConfigureAwait(true);
        }
    }

    private async Task AsMigratorAsync(YafTestDatabase database, Func<NpgsqlConnection, NpgsqlCommand> create)
    {
        var connection = new NpgsqlConnection(database.MigratorConnectionString);
        await using (connection.ConfigureAwait(true))
        {
            await connection.OpenAsync(_ct).ConfigureAwait(true);
            var command = create(connection);
            await using (command.ConfigureAwait(true))
            {
                await command.ExecuteNonQueryAsync(_ct).ConfigureAwait(true);
            }
        }
    }

    // Runs the command it creates as the container's superuser in the database, with the runtime role's name in the session setting
    // yaf_test.role: ALTER ROLE and ALTER TABLE take no parameter.
    private async Task AsAdministratorAsync(YafTestDatabase database, Func<NpgsqlConnection, NpgsqlCommand> create)
    {
        var connectionString = new NpgsqlConnectionStringBuilder(postgres.ConnectionString)
        {
            Database = new NpgsqlConnectionStringBuilder(database.MigratorConnectionString).Database,
        }.ConnectionString;
        var connection = new NpgsqlConnection(connectionString);
        await using (connection.ConfigureAwait(true))
        {
            await connection.OpenAsync(_ct).ConfigureAwait(true);
            var setting = new NpgsqlCommand("SELECT set_config('yaf_test.role', $1, false)", connection)
            {
                Parameters = { new() { Value = database.RuntimeRole } },
            };
            await using (setting.ConfigureAwait(true))
            {
                await setting.ExecuteNonQueryAsync(_ct).ConfigureAwait(true);
            }

            var command = create(connection);
            await using (command.ConfigureAwait(true))
            {
                await command.ExecuteNonQueryAsync(_ct).ConfigureAwait(true);
            }
        }
    }
}
