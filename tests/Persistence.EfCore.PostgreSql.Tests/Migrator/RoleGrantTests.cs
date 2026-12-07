using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Persistence.EfCore;
using YAF.Persistence.EfCore.Migrator;
using YAF.Persistence.EfCore.PostgreSql;
using YAF.Persistence.EfCore.PostgreSql.Tenancy;
using YAF.Testing;
using YAF.Testing.Integration;

namespace Persistence.EfCore.PostgreSql.Tests.Migrator;

// After migrating, the migrator grants the role of Postgres:Roles:<name>:Runtime reading and writing the rows of the model's tables, now
// and for the tables it creates later, only reading the migration history, only inserting into and reading the append-only tables, nothing
// on their months, and nothing else (05 §4 item 3, §9; 09 §1 S5; plan 0018, T34; plan 0019, T7; plan 0023, T40).
[Trait("Category", "Docker")]
[Control("S5")]
public sealed class RoleGrantTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private const string Dml = "DELETE,INSERT,SELECT,UPDATE";

    private const string AppendOnly = "INSERT,SELECT";

    // The append-only tables of 05 §4 and yaf_audit_anchor (plan 0023, T40): the test model has the four audit tables, and the two event
    // tables once T50 adds them.
    private static readonly string[] s_appendOnly =
    [
        "yaf_audit", "yaf_audit_seals", "yaf_audit_checkpoints", "yaf_audit_anchor", "yaf_business_events", "yaf_security_events",
    ];

    private static readonly string[] s_auditTables = ["yaf_audit", "yaf_audit_seals", "yaf_audit_checkpoints", "yaf_audit_anchor"];

    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Migrate_GrantsDmlToTheRuntimeRole()
    {
        var database = await postgres.CreateDatabaseWithRolesAsync($"grants_{Guid.CreateVersion7():N}");
        await using var services = MigratedDatabase.Services(database, database.RuntimeRole);

        var history = HistoryTable(services);

        await services.GetRequiredService<IDatabaseMigrator<CourseContext>>().MigrateAsync(_ct);

        var privileges = await QueryAsync(database.RuntimeConnectionString, connection => new(TablePrivileges, connection));
        var months = await QueryAsync(
            database.RuntimeConnectionString,
            connection => new(AppendOnlyMonths, connection) { Parameters = { new() { Value = s_appendOnly } } });
        privileges.Should().Contain([$"{history}:SELECT", "courses:" + Dml, .. s_auditTables.Select(table => $"{table}:{AppendOnly}")]);
        months.Should().NotBeEmpty();
        privileges.Should().BeEquivalentTo(privileges.Select(row => Expected(row.Split(':')[0], history, months)));
    }

    [Fact]
    public async Task RuntimeRole_MayOnlyReadTheMigrationHistory()
    {
        var database = await postgres.CreateDatabaseWithRolesAsync($"grants_{Guid.CreateVersion7():N}");
        await using var services = MigratedDatabase.Services(database, database.RuntimeRole);
        var history = HistoryTable(services);

        await services.GetRequiredService<IDatabaseMigrator<CourseContext>>().MigrateAsync(_ct);

        (await QueryAsync(
                database.RuntimeConnectionString,
                connection => new(HistoryPrivileges, connection) { Parameters = { new() { Value = history } } }))
            .Should().Equal("SELECT:true", "INSERT:false", "UPDATE:false", "DELETE:false");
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

    [Fact]
    public async Task NamedSchema_IsUsableByTheRuntimeRoleOnlyAfterMigrating()
    {
        var database = await postgres.CreateDatabaseWithRolesAsync($"grants_{Guid.CreateVersion7():N}");
        await CreateTablesAsync(database);
        var store = () => StoreAndCountAsync(database);
        (await store.Should().ThrowAsync<DbUpdateException>()).WithInnerException<PostgresException>()
            .Which.SqlState.Should().Be(PostgresErrorCodes.InsufficientPrivilege);
        await using var services = ShelfServices(database, database.RuntimeConnectionString);

        await services.GetRequiredService<IDatabaseMigrator<ShelfContext>>().MigrateAsync(_ct);

        (await store()).Should().Be(1);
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

    // Each month of schema public whose parent is named in $1.
    private const string AppendOnlyMonths =
        """
        SELECT child.relname::text
        FROM pg_inherits i
            JOIN pg_class child ON child.oid = i.inhrelid
            JOIN pg_class parent ON parent.oid = i.inhparent
            JOIN pg_namespace n ON n.oid = parent.relnamespace
        WHERE n.nspname = 'public' AND parent.relname = ANY ($1)
        """;

    // As the login, whether it holds each of SELECT, INSERT, UPDATE and DELETE on the table named by $1, as "PRIVILEGE:true|false".
    private const string HistoryPrivileges =
        """
        SELECT u.privilege || ':' || has_table_privilege(current_user, $1, u.privilege)::text
        FROM unnest(ARRAY['SELECT', 'INSERT', 'UPDATE', 'DELETE']) WITH ORDINALITY AS u(privilege, position)
        ORDER BY u.position
        """;

    // "table:PRIVILEGE,…" as the runtime role must hold them: on the history only SELECT, on an append-only table INSERT and SELECT, on a
    // month of one nothing, on every other table the DML.
    private static string Expected(string table, string history, List<string> months)
        => table == history ? $"{table}:SELECT"
            : s_appendOnly.Contains(table) ? $"{table}:{AppendOnly}"
            : months.Contains(table) ? $"{table}:"
            : $"{table}:{Dml}";

    // The migration history table the course context's options name.
    private static string HistoryTable(ServiceProvider services)
        => RelationalOptionsExtension.Extract(services.GetRequiredService<DbContextOptions<CourseContext>>()).MigrationsHistoryTableName!;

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

    // The services of AddYafPostgres for a context whose model lives in schema shelf, its context connected with the connection string.
    private static ServiceProvider ShelfServices(YafTestDatabase database, string connectionString)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
        builder.Configuration.AddInMemoryCollection(
        [
            KeyValuePair.Create<string, string?>("ConnectionStrings:shelves", connectionString),
            KeyValuePair.Create<string, string?>("ConnectionStrings:shelves-migrator", database.MigratorConnectionString),
            KeyValuePair.Create<string, string?>("Postgres:Roles:shelves:Runtime", database.RuntimeRole),
        ]);
        builder.Services.AddSingleton<IExecutionContextAccessor>(FakeExecutionContext.ForUser(UserId.New(), TenantId.New()));
        builder.Services.AddSingleton(new TestClock().TimeProvider);
        builder.AddYafPostgres<ShelfContext>("shelves");
        return builder.Services.BuildServiceProvider();
    }

    private static ShelfContext Shelf(IServiceScope scope)
        => new(
            scope.ServiceProvider.GetRequiredService<DbContextOptions<ShelfContext>>(),
            scope.ServiceProvider.GetRequiredService<IYafDbContextServices>());

    // Creates schema shelf and its table without a migration, as the migrator login, and puts the table under row-level security, which
    // the migrator checks.
    private async Task CreateTablesAsync(YafTestDatabase database)
    {
        var services = ShelfServices(database, database.MigratorConnectionString);
        await using var disposeServices = services.ConfigureAwait(true);
        using var scope = services.CreateScope();
        var context = Shelf(scope);
        await using (context.ConfigureAwait(true))
        {
            await context.GetService<IRelationalDatabaseCreator>().CreateTablesAsync(_ct).ConfigureAwait(true);
            var table = context.Model.FindEntityType(typeof(ShelfItemData))!;
            var policy = new MigrationBuilder(context.Database.ProviderName)
                .EnableYafRowLevelSecurity(table.GetTableName()!, table.GetSchema());
            foreach (var command in context.GetService<IMigrationsSqlGenerator>().Generate(policy.Operations))
            {
                await command.ExecuteNonQueryAsync(context.GetService<IRelationalConnection>(), cancellationToken: _ct).ConfigureAwait(true);
            }
        }
    }

    // Stores an item and counts the items, as the runtime login.
    private async Task<int> StoreAndCountAsync(YafTestDatabase database)
    {
        var services = ShelfServices(database, database.RuntimeConnectionString);
        await using var disposeServices = services.ConfigureAwait(true);
        using var scope = services.CreateScope();
        var context = Shelf(scope);
        await using (context.ConfigureAwait(true))
        {
            context.Add(new ShelfItemData { Id = Guid.CreateVersion7() });
            await context.SaveChangesAsync(_ct).ConfigureAwait(true);
            return await context.Set<ShelfItemData>().CountAsync(_ct).ConfigureAwait(true);
        }
    }

    private sealed class ShelfItemData : AggregateData;

    // No migration of its own: the migrator applies none and grants on the model's schema.
    private sealed class ShelfContext(DbContextOptions<ShelfContext> options, IYafDbContextServices services)
        : YafDbContext(options, services)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.HasDefaultSchema("shelf");
            modelBuilder.Entity<ShelfItemData>();
            modelBuilder.ApplyYafModel(this);
        }
    }
}
