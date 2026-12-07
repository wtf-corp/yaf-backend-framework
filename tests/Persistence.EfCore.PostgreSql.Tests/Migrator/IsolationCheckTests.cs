using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging.Testing;
using Npgsql;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using YAF.Application.Context;
using YAF.Application.Telemetry;
using YAF.Core.Ids;
using YAF.Persistence.EfCore.Migrator;
using YAF.Persistence.EfCore.PostgreSql;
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
    // The switch is on: it turns only a table's missing row-level security into a warning, never the role's checks (plan 0020, T31).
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

                var check = async () => await IsolationCheck.CheckAsync(
                    connection, context.Model, missing, disableRowLevelSecurity: true, NullLogger.Instance, _ct).ConfigureAwait(true);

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

    // With Persistence:DisableRowLevelSecurity on, the app chose a database without policies: the migrator finishes and warns, naming the
    // table (05 §4 item 2, as amended by plan 0020, Q5).
    [Fact]
    public async Task SwitchOn_TenantTableWithoutPolicy_IsAWarning()
    {
        var database = await MigratedDatabase.CreateAsync(postgres, $"isolation_{Guid.CreateVersion7():N}", _ct);
        await AsMigratorAsync(database, connection => new("DROP POLICY yaf_tenant ON lessons", connection));

        var logs = await MigrateWithSwitchAsync(database, "true");

        logs.Should().ContainSingle(record => record.Id.Id == TelemetryCatalog.RowLevelSecurityNotEnforced)
            .Which.Should().Match<FakeLogRecord>(record => record.Level == LogLevel.Warning
                && record.GetStructuredStateValue("Table") == "public.lessons");
    }

    [Fact]
    public async Task SwitchOff_TenantTableWithoutPolicy_StillFails()
    {
        var database = await MigratedDatabase.CreateAsync(postgres, $"isolation_{Guid.CreateVersion7():N}", _ct);
        await AsMigratorAsync(database, connection => new("DROP POLICY yaf_tenant ON lessons", connection));

        var migrate = () => MigrateWithSwitchAsync(database, "false");

        (await migrate.Should().ThrowAsync<InvalidOperationException>()).WithMessage("*'public.lessons'*yaf_tenant*");
    }

    // The switch turns only a table's missing row-level security into a warning: a tenant table that is not there still fails (05 §4
    // item 2, as amended by plan 0020, Q5; #1083).
    [Fact]
    public async Task SwitchOn_TenantTableMissing_StillFails()
    {
        var database = await MigratedDatabase.CreateAsync(postgres, $"isolation_{Guid.CreateVersion7():N}", _ct);
        await AsMigratorAsync(database, connection => new("DROP TABLE lessons", connection));

        var migrate = () => MigrateWithSwitchAsync(database, "true");

        (await migrate.Should().ThrowAsync<InvalidOperationException>()).WithMessage("*'public.lessons'*does not exist*");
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

    // The services of MigratedDatabase.Services with the switch set to the value and the logs collected; returns the records.
    private async Task<IReadOnlyList<FakeLogRecord>> MigrateWithSwitchAsync(YafTestDatabase database, string disableRowLevelSecurity)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
        builder.Configuration.AddInMemoryCollection(
        [
            KeyValuePair.Create<string, string?>("ConnectionStrings:courses", database.RuntimeConnectionString),
            KeyValuePair.Create<string, string?>("ConnectionStrings:courses-migrator", database.MigratorConnectionString),
            KeyValuePair.Create<string, string?>("Postgres:Roles:courses:Runtime", database.RuntimeRole),
            KeyValuePair.Create<string, string?>("Persistence:DisableRowLevelSecurity", disableRowLevelSecurity),
        ]);
        builder.Logging.AddFakeLogging();
        builder.Services.AddSingleton<IExecutionContextAccessor>(FakeExecutionContext.ForUser(UserId.New(), TenantId.New()));
        builder.Services.AddSingleton(new TestClock().TimeProvider);
        TestKeys.AddTo(builder);
        builder.AddYafPostgres<CourseContext>("courses");
        var services = builder.Services.BuildServiceProvider();
        await using (services.ConfigureAwait(true))
        {
            await services.GetRequiredService<IDatabaseMigrator<CourseContext>>().MigrateAsync(_ct).ConfigureAwait(true);
            return services.GetRequiredService<FakeLogCollector>().GetSnapshot();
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
