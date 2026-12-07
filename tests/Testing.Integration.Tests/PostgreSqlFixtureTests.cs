using IntegrationTestApp;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using YAF.Testing.Integration;

namespace Testing.Integration.Tests;

// A class fixture: the class is its own xUnit collection, so its tests share one container. A collection definition shared by several
// classes must be public, which CA1515 refuses in a test project (an executable).
[Trait("Category", "Docker")]
public sealed class PostgreSqlFixtureTests(YafPostgreSqlFixture fixture) : IClassFixture<YafPostgreSqlFixture>
{
    [Fact]
    public async Task CreateDatabase_ReturnsAConnectableDatabase()
    {
        var connectionString = await fixture.CreateDatabaseAsync("connectable").ConfigureAwait(true);

        var (current, _) = await CatalogAsync(connectionString).ConfigureAwait(true);

        current.Should().Be("connectable");
    }

    [Fact]
    public async Task Fixture_StartsOneContainer()
    {
        var first = await fixture.CreateDatabaseAsync("one_container_a").ConfigureAwait(true);
        await fixture.CreateDatabaseAsync("one_container_b").ConfigureAwait(true);

        var (_, databases) = await CatalogAsync(first).ConfigureAwait(true);

        databases.Should().Contain(["one_container_a", "one_container_b"]);
    }

    [Fact]
    public async Task CreateDatabase_ExistingName_ThrowsWithTheServersMessage()
    {
        await fixture.CreateDatabaseAsync("existing").ConfigureAwait(true);

        var create = () => fixture.CreateDatabaseAsync("existing");

        await create.Should().ThrowAsync<InvalidOperationException>().WithMessage("*already exists*").ConfigureAwait(true);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Upper")]
    [InlineData("x; DROP DATABASE postgres")]
    public async Task CreateDatabase_NameOutsideTheAllowedCharacters_Throws(string name)
    {
        var create = () => fixture.CreateDatabaseAsync(name);

        await create.Should().ThrowAsync<ArgumentException>().ConfigureAwait(true);
    }

    // PostgreSQL truncates a longer name to 63 bytes with only a NOTICE, so the database would not have the name the caller gave.
    [Fact]
    public async Task CreateDatabase_NameOver63Bytes_Throws()
    {
        var create = () => fixture.CreateDatabaseAsync(new string('a', 64));

        await create.Should().ThrowAsync<ArgumentException>().WithParameterName("name").ConfigureAwait(true);
    }

    [Fact]
    public async Task CreateDatabase_NameOf63Bytes_IsKept()
    {
        var name = new string('b', 63);

        var (current, _) = await CatalogAsync(await fixture.CreateDatabaseAsync(name).ConfigureAwait(true)).ConfigureAwait(true);

        current.Should().Be(name);
    }

    [Fact]
    public async Task CreateDatabaseWithRoles_RuntimeRoleIsNoSuperuserAndOwnsNothing()
    {
        var database = await fixture.CreateDatabaseWithRolesAsync("runtime_role").ConfigureAwait(true);

        var row = await QueryAsync(
            database.RuntimeConnectionString,
            static connection => new NpgsqlCommand(
                """
                SELECT current_user::text, r.rolsuper, r.rolbypassrls,
                       (SELECT count(*) FROM pg_class WHERE relowner = r.oid) + (SELECT count(*) FROM pg_database WHERE datdba = r.oid)
                       + (SELECT count(*) FROM pg_namespace WHERE nspowner = r.oid)
                FROM pg_roles r WHERE r.rolname = current_user
                """,
                connection)).ConfigureAwait(true);

        row.Should().Equal(database.RuntimeRole, false, false, 0L);
    }

    [Fact]
    public async Task MigratorRole_OwnsTheDatabase()
    {
        var database = await fixture.CreateDatabaseWithRolesAsync("migrator_role").ConfigureAwait(true);

        var row = await QueryAsync(
            database.MigratorConnectionString,
            static connection => new NpgsqlCommand(
                """
                SELECT current_database()::text, pg_get_userbyid(d.datdba) = current_user, r.rolsuper, r.rolbypassrls, r.rolcreatedb
                FROM pg_database d, pg_roles r WHERE d.datname = current_database() AND r.rolname = current_user
                """,
                connection)).ConfigureAwait(true);

        row.Should().Equal("migrator_role", true, false, false, false);
    }

    // 05 §4: the maintenance role gets its rights from the migrator's grants alone, so the login itself may only connect.
    [Fact]
    public async Task CreateDatabaseWithRolesAsync_CreatesAMaintenanceLoginWithConnectOnly()
    {
        var database = await fixture.CreateDatabaseWithRolesAsync("maintenance_role").ConfigureAwait(true);

        var row = await QueryAsync(
            database.MaintenanceConnectionString!,
            static connection => new NpgsqlCommand(
                """
                SELECT current_user::text, r.rolsuper, r.rolbypassrls, r.rolcreatedb, r.rolcreaterole,
                       has_database_privilege(current_database(), 'CREATE'), has_database_privilege(current_database(), 'TEMPORARY'),
                       has_schema_privilege('public', 'CREATE'),
                       (SELECT count(*) FROM pg_auth_members WHERE member = r.oid),
                       (SELECT count(*) FROM pg_class WHERE relowner = r.oid) + (SELECT count(*) FROM pg_database WHERE datdba = r.oid)
                       + (SELECT count(*) FROM pg_namespace WHERE nspowner = r.oid)
                FROM pg_roles r WHERE r.rolname = current_user
                """,
                connection)).ConfigureAwait(true);

        row.Should().Equal(database.MaintenanceRole!, false, false, false, false, false, false, false, 0L, 0L);
    }

    [Fact]
    public async Task Factory_PassesTheMaintenanceConnectionAndRole()
    {
        using var factory = new YafWebApplicationFactory<Program, TestAppContext>("app");
        await factory.InitializeAsync().ConfigureAwait(true);
        var configuration = factory.Services.GetRequiredService<IConfiguration>();

        var row = await QueryAsync(
            configuration.GetConnectionString("app-maintenance")!,
            static connection => new NpgsqlCommand("SELECT current_user::text", connection)).ConfigureAwait(true);

        row.Should().Equal("app_maintenance");
        configuration["Postgres:Roles:app:Maintenance"].Should().Be("app_maintenance");
    }

    [Fact]
    public async Task RuntimeRole_CannotCreateATable()
    {
        var database = await fixture.CreateDatabaseWithRolesAsync("runtime_no_create").ConfigureAwait(true);

        var create = () => QueryAsync(database.RuntimeConnectionString, static connection => new NpgsqlCommand("CREATE TABLE intruder (id int)", connection));

        (await create.Should().ThrowAsync<PostgresException>().ConfigureAwait(true)).Which.SqlState.Should().Be(PostgresErrorCodes.InsufficientPrivilege);
    }

    // Role names are the database name with a suffix; PostgreSQL would truncate one over 63 bytes with only a NOTICE (#603 item 40).
    [Fact]
    public async Task LongName_StaysWithin63Bytes()
    {
        var database = await fixture.CreateDatabaseWithRolesAsync(new string('c', 63)).ConfigureAwait(true);

        var row = await QueryAsync(
            database.RuntimeConnectionString,
            static connection => new NpgsqlCommand("SELECT current_user::text, octet_length(current_user::text)", connection)).ConfigureAwait(true);

        row.Should().Equal(database.RuntimeRole, 63);
    }

    // Roles belong to the cluster, so two long database names that share the part kept before the cap must still get roles of their own.
    [Fact]
    public async Task LongNames_WithACommonPrefix_GetDistinctRoles()
    {
        var first = await fixture.CreateDatabaseWithRolesAsync(new string('d', 62) + "1").ConfigureAwait(true);

        var second = await fixture.CreateDatabaseWithRolesAsync(new string('d', 62) + "2").ConfigureAwait(true);

        second.RuntimeRole.Should().NotBe(first.RuntimeRole).And.HaveLength(63);
    }

    // The values of the first row of the command's result, or none for a statement without one.
    private static async Task<object[]> QueryAsync(string connectionString, Func<NpgsqlConnection, NpgsqlCommand> createCommand)
    {
        var connection = new NpgsqlConnection(connectionString);
        await using (connection.ConfigureAwait(true))
        {
            await connection.OpenAsync(TestContext.Current.CancellationToken).ConfigureAwait(true);
            var command = createCommand(connection);
            await using (command.ConfigureAwait(true))
            {
                var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken).ConfigureAwait(true);
                await using (reader.ConfigureAwait(true))
                {
                    if (!await reader.ReadAsync(TestContext.Current.CancellationToken).ConfigureAwait(true))
                    {
                        return [];
                    }

                    var values = new object[reader.FieldCount];
                    reader.GetValues(values);
                    return values;
                }
            }
        }
    }

    // The database the connection string opens, and every database of the server it reaches (pg_database is shared by the cluster).
    private static async Task<(string Current, string[] All)> CatalogAsync(string connectionString)
    {
        var connection = new NpgsqlConnection(connectionString);
        await using (connection.ConfigureAwait(true))
        {
            await connection.OpenAsync(TestContext.Current.CancellationToken).ConfigureAwait(true);
            var command = new NpgsqlCommand("SELECT current_database(), array_agg(datname::text) FROM pg_database", connection);
            await using (command.ConfigureAwait(true))
            {
                var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken).ConfigureAwait(true);
                await using (reader.ConfigureAwait(true))
                {
                    await reader.ReadAsync(TestContext.Current.CancellationToken).ConfigureAwait(true);
                    return (reader.GetString(0), await reader.GetFieldValueAsync<string[]>(1, TestContext.Current.CancellationToken).ConfigureAwait(true));
                }
            }
        }
    }
}
