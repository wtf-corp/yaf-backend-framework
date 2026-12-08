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

namespace Persistence.EfCore.PostgreSql.Tests.Audit;

// 05 §4 (row maintenance); 09 §1 S5; 10 §2; plan 0023, T42, Q6: the migrator grants the role of Postgres:Roles:<name>:Maintenance CONNECT,
// USAGE on the schema and EXECUTE on the two partition functions, and nothing else, and refuses to finish when that role could do more.
// Without the key it grants that role nothing. The migrator's clock is TestClock's, so this month is January 2026.
[Trait("Category", "Docker")]
[Control("S5")]
public sealed class MaintenanceRoleTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private const string Key = "Postgres:Roles:courses:Maintenance";

    // The maintenance role's entries in the access lists of the database's schemas and functions, and its privileges on its tables.
    private const string Grants =
        """
        SELECT 'schema:' || n.nspname FROM pg_namespace n, aclexplode(n.nspacl) a
        WHERE a.grantee = current_setting('yaf_test.role')::regrole
        UNION ALL
        SELECT 'function:' || p.proname FROM pg_proc p, aclexplode(p.proacl) a
        WHERE a.grantee = current_setting('yaf_test.role')::regrole
        UNION ALL
        SELECT 'table:' || c.relname FROM pg_class c
        WHERE c.relkind IN ('r', 'p') AND c.relnamespace = 'public'::regnamespace
            AND has_table_privilege(current_setting('yaf_test.role'), c.oid, 'SELECT, INSERT, UPDATE, DELETE, TRUNCATE, REFERENCES, TRIGGER')
        """;

    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    [Fact]
    public async Task MaintenanceRole_DropsTableDirectly_IsRefused()
    {
        var database = await CreateAsync();
        await MigrateAsync(database, database.MaintenanceRole);
        await MaintenanceAsync(database, c => new("SELECT yaf_create_month('yaf_audit', DATE '2026-03-01')", c));

        var drop = () => MaintenanceAsync(database, c => new("DROP TABLE yaf_audit_y2026m03", c));

        (await drop.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(PostgresErrorCodes.InsufficientPrivilege);
    }

    [Fact]
    public async Task MaintenanceRole_ExecutesCreateMonth_Succeeds()
    {
        var database = await CreateAsync();
        await MigrateAsync(database, database.MaintenanceRole);

        var created = await MaintenanceAsync(database, c => new("SELECT yaf_create_month('yaf_audit', DATE '2026-04-01')", c));

        created.Should().Equal("yaf_audit_y2026m04");
    }

    [Fact]
    public async Task MaintenanceRole_ReadsOrWritesABusinessTable_IsRefused()
    {
        var database = await CreateAsync();
        await MigrateAsync(database, database.MaintenanceRole);

        var read = () => MaintenanceAsync(database, c => new("SELECT count(*)::text FROM courses", c));
        var write = () => MaintenanceAsync(database, c => new("DELETE FROM courses", c));

        (await read.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(PostgresErrorCodes.InsufficientPrivilege);
        (await write.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(PostgresErrorCodes.InsufficientPrivilege);
    }

    [Fact]
    public async Task Migrate_GrantsTheMaintenanceRoleTheFunctionsAndNothingElse()
    {
        var database = await CreateAsync();

        await MigrateAsync(database, database.MaintenanceRole);

        (await MigratorAsync(database, c => new(Grants, c)))
            .Should().BeEquivalentTo("schema:public", "function:yaf_create_month", "function:yaf_drop_month");
    }

    [Fact]
    public async Task Migrate_MaintenanceRoleIsSuperuser_FailsNamingTheKey()
    {
        var database = await CreateAsync();
        await AdministratorAsync(database, c => new("DO $$ BEGIN EXECUTE format('ALTER ROLE %I SUPERUSER', current_setting('yaf_test.role')); END $$", c));

        var migrate = () => MigrateAsync(database, database.MaintenanceRole);

        (await migrate.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().Contain(Key).And.Contain("superuser");
    }

    [Fact]
    public async Task Migrate_MaintenanceRoleHasBypassRls_FailsNamingTheKey()
    {
        var database = await CreateAsync();
        await AdministratorAsync(database, c => new("DO $$ BEGIN EXECUTE format('ALTER ROLE %I BYPASSRLS', current_setting('yaf_test.role')); END $$", c));

        var migrate = () => MigrateAsync(database, database.MaintenanceRole);

        (await migrate.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().Contain(Key).And.Contain("BYPASSRLS");
    }

    [Fact]
    public async Task Migrate_MaintenanceRoleMissing_IsRefused()
    {
        var database = await CreateAsync();
        var missing = $"missing_{Guid.CreateVersion7():N}";

        var migrate = () => MigrateAsync(database, missing);

        (await migrate.Should().ThrowAsync<InvalidOperationException>()).Which.Message
            .Should().Contain(Key).And.Contain(missing).And.Contain("does not exist");
    }

    // In a schema outside the model, which the migrator does not grant on.
    [Fact]
    public async Task Migrate_MaintenanceRoleOwnsATable_Fails()
    {
        var database = await CreateAsync();
        await AdministratorAsync(
            database,
            c => new(
                """
                DO $$ BEGIN
                    CREATE SCHEMA elsewhere;
                    CREATE TABLE elsewhere.stray (id integer);
                    EXECUTE format('ALTER TABLE elsewhere.stray OWNER TO %I', current_setting('yaf_test.role'));
                END $$
                """,
                c));

        var migrate = () => MigrateAsync(database, database.MaintenanceRole);

        (await migrate.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().Contain(Key).And.Contain("stray");
    }

    [Fact]
    public async Task Migrate_MaintenanceRoleHasAPrivilegeOnABusinessTable_Fails()
    {
        var database = await CreateAsync();
        await MigrateAsync(database, maintenanceRole: null);
        await MigratorAsync(
            database, c => new("DO $$ BEGIN EXECUTE format('GRANT SELECT ON courses TO %I', current_setting('yaf_test.role')); END $$", c));

        var migrate = () => MigrateAsync(database, database.MaintenanceRole);

        (await migrate.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().Contain(Key).And.Contain("courses");
    }

    [Fact]
    public async Task Migrate_NoMaintenanceRoleConfigured_GrantsNothing()
    {
        var database = await CreateAsync();

        await MigrateAsync(database, maintenanceRole: null);

        (await MigratorAsync(database, c => new(Grants, c))).Should().BeEmpty();
    }

    private Task<YafTestDatabase> CreateAsync() => postgres.CreateDatabaseWithRolesAsync($"maintenance_{Guid.CreateVersion7():N}");

    // Migrates with the migrator of AddYafPostgres, as MigratedDatabase does, with Postgres:Roles:courses:Maintenance set to the role
    // unless it is null.
    private async Task MigrateAsync(YafTestDatabase database, string? maintenanceRole)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
        builder.Configuration.AddInMemoryCollection(
        [
            KeyValuePair.Create<string, string?>("ConnectionStrings:courses", database.RuntimeConnectionString),
            KeyValuePair.Create<string, string?>("ConnectionStrings:courses-migrator", database.MigratorConnectionString),
            KeyValuePair.Create<string, string?>("Postgres:Roles:courses:Runtime", database.RuntimeRole),
            KeyValuePair.Create(Key, maintenanceRole),
        ]);
        builder.Services.AddSingleton<IExecutionContextAccessor>(FakeExecutionContext.ForUser(UserId.New(), TenantId.New()));
        builder.Services.AddSingleton(new TestClock().TimeProvider);
        TestKeys.AddTo(builder);
        builder.AddYafPostgres<CourseContext>("courses");
        var services = builder.Services.BuildServiceProvider();
        await using (services.ConfigureAwait(true))
        {
            await services.GetRequiredService<IDatabaseMigrator<CourseContext>>().MigrateAsync(_ct).ConfigureAwait(true);
        }
    }

    private Task<List<string>> MaintenanceAsync(YafTestDatabase database, Func<NpgsqlConnection, NpgsqlCommand> create)
        => RunAsync(database, database.MaintenanceConnectionString!, create);

    private Task<List<string>> MigratorAsync(YafTestDatabase database, Func<NpgsqlConnection, NpgsqlCommand> create)
        => RunAsync(database, database.MigratorConnectionString, create);

    // As the container's superuser, in the test database.
    private Task<List<string>> AdministratorAsync(YafTestDatabase database, Func<NpgsqlConnection, NpgsqlCommand> create)
        => RunAsync(
            database,
            new NpgsqlConnectionStringBuilder(postgres.ConnectionString)
            {
                Database = new NpgsqlConnectionStringBuilder(database.MigratorConnectionString).Database,
            }.ConnectionString,
            create);

    // Runs the command it creates in one transaction, with the maintenance role's name in the setting yaf_test.role, since GRANT and ALTER
    // take no parameter; returns the first column of its rows as text.
    private async Task<List<string>> RunAsync(
        YafTestDatabase database, string connectionString, Func<NpgsqlConnection, NpgsqlCommand> create)
    {
        var connection = new NpgsqlConnection(connectionString);
        await using (connection.ConfigureAwait(true))
        {
            await connection.OpenAsync(_ct).ConfigureAwait(true);
            var transaction = await connection.BeginTransactionAsync(_ct).ConfigureAwait(true);
            await using (transaction.ConfigureAwait(true))
            {
                var setting = new NpgsqlCommand("SELECT set_config('yaf_test.role', $1, true)", connection, transaction)
                {
                    Parameters = { new() { Value = database.MaintenanceRole! } },
                };
                await using (setting.ConfigureAwait(true))
                {
                    await setting.ExecuteNonQueryAsync(_ct).ConfigureAwait(true);
                }

                var rows = new List<string>();
                var command = create(connection);
                await using (command.ConfigureAwait(true))
                {
                    var reader = await command.ExecuteReaderAsync(_ct).ConfigureAwait(true);
                    await using (reader.ConfigureAwait(true))
                    {
                        while (await reader.ReadAsync(_ct).ConfigureAwait(true))
                        {
                            rows.Add(reader.GetString(0));
                        }
                    }
                }

                await transaction.CommitAsync(_ct).ConfigureAwait(true);
                return rows;
            }
        }
    }
}
