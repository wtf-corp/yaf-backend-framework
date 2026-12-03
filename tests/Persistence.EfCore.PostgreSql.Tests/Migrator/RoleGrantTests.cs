using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using YAF.Persistence.EfCore.Migrator;
using YAF.Testing;
using YAF.Testing.Integration;

namespace Persistence.EfCore.PostgreSql.Tests.Migrator;

// After migrating, the migrator grants the role of Postgres:Roles:<name>:Runtime reading and writing the rows of the model's tables, now
// and for the tables it creates later, and nothing else (05 §4 item 3, §9; 09 §1 S5; plan 0018, T34).
[Trait("Category", "Docker")]
[Control("S5")]
public sealed class RoleGrantTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private const string Dml = "DELETE,INSERT,SELECT,UPDATE";

    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Migrate_GrantsDmlToTheRuntimeRole()
    {
        var database = await postgres.CreateDatabaseWithRolesAsync($"grants_{Guid.CreateVersion7():N}");
        await using var services = MigratedDatabase.Services(database, database.RuntimeRole);

        await services.GetRequiredService<IDatabaseMigrator<CourseContext>>().MigrateAsync(_ct);

        (await QueryAsync(database.RuntimeConnectionString, connection => new(TablePrivileges, connection))).Should().NotBeEmpty()
            .And.OnlyContain(table => table.EndsWith($":{Dml}", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RuntimeRole_CannotAlterATable()
    {
        var database = await MigratedDatabase.CreateAsync(postgres, $"grants_{Guid.CreateVersion7():N}", _ct);

        var alter = () => QueryAsync(
            database.RuntimeConnectionString, connection => new("ALTER TABLE courses ADD COLUMN extra integer", connection));

        (await alter.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(PostgresErrorCodes.InsufficientPrivilege);
    }

    [Fact]
    public async Task LaterTable_IsGrantedByDefaultPrivileges()
    {
        var database = await MigratedDatabase.CreateAsync(postgres, $"grants_{Guid.CreateVersion7():N}", _ct);
        await QueryAsync(database.MigratorConnectionString, connection => new("CREATE TABLE later (id integer)", connection));

        var privileges = await QueryAsync(database.RuntimeConnectionString, connection => new(TablePrivileges, connection));

        privileges.Should().Contain($"later:{Dml}");
    }

    [Fact]
    public async Task RuntimeRole_Missing_FailsNamingTheKey()
    {
        var database = await postgres.CreateDatabaseWithRolesAsync($"grants_{Guid.CreateVersion7():N}");
        await using var services = MigratedDatabase.Services(database, runtimeRole: null);

        var migrate = () => services.GetRequiredService<IDatabaseMigrator<CourseContext>>().MigrateAsync(_ct);

        (await migrate.Should().ThrowAsync<InvalidOperationException>()).WithMessage("*Postgres:Roles:courses:Runtime*");
    }

    [Fact]
    public async Task Fixtures_GetTheirGrantsFromTheMigrator()
    {
        var database = await MigratedDatabase.CreateAsync(postgres, $"grants_{Guid.CreateVersion7():N}", _ct);

        var defaults = await QueryAsync(
            database.MigratorConnectionString,
            connection => new(
                """
                SELECT r.rolname || ':' || string_agg(a.privilege_type, ',' ORDER BY a.privilege_type)
                FROM pg_default_acl d, aclexplode(d.defaclacl) a JOIN pg_roles r ON r.oid = a.grantee
                WHERE d.defaclobjtype = 'r'
                GROUP BY r.rolname
                """,
                connection));

        defaults.Should().Equal($"{database.RuntimeRole}:{Dml}");
    }

    // As the login, each table of schema public with the privileges the login holds on it, as "table:PRIVILEGE,…".
    private const string TablePrivileges =
        """
        SELECT t.tablename || ':' || coalesce(string_agg(p.privilege_type, ',' ORDER BY p.privilege_type), '')
        FROM pg_tables t
        LEFT JOIN information_schema.table_privileges p
            ON p.table_schema = t.schemaname AND p.table_name = t.tablename AND p.grantee = current_user
        WHERE t.schemaname = 'public'
        GROUP BY t.tablename
        """;

    // Runs the command it creates as the login, outside any context so that no interceptor changes it; returns the first column of its
    // rows.
    private async Task<List<string>> QueryAsync(string connectionString, Func<NpgsqlConnection, NpgsqlCommand> create)
    {
        var connection = new NpgsqlConnection(connectionString);
        await using (connection.ConfigureAwait(true))
        {
            await connection.OpenAsync(_ct).ConfigureAwait(true);
            var command = create(connection);
            await using (command.ConfigureAwait(true))
            {
                var reader = await command.ExecuteReaderAsync(_ct).ConfigureAwait(true);
                await using (reader.ConfigureAwait(true))
                {
                    var rows = new List<string>();
                    while (await reader.ReadAsync(_ct).ConfigureAwait(true))
                    {
                        rows.Add(reader.GetString(0));
                    }

                    return rows;
                }
            }
        }
    }
}
