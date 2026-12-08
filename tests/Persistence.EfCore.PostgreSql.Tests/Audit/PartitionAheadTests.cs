using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Npgsql;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using YAF.Application.Telemetry;
using YAF.Core.Ids;
using YAF.Persistence.EfCore.Migrator;
using YAF.Persistence.EfCore.PostgreSql.Audit;
using YAF.Testing;
using YAF.Testing.Integration;
using static Persistence.EfCore.PostgreSql.Tests.Protection.RepositoryProtectionTests;

namespace Persistence.EfCore.PostgreSql.Tests.Audit;

// The maintenance role creates months ahead of each table partitioned by month, only through yaf_create_month (05 §7, Retention by
// partition; §9; plan 0023, T78, Q2, Q6). The migrator's clock stands in January 2026, so it creates January and February 2026; the
// database's clock decides which months EnsureAheadAsync creates, all later than those.
[Trait("Category", "Docker")]
[Control("S5")]
public sealed class PartitionAheadTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private const string MaintenanceKey = "ConnectionStrings:courses-maintenance";

    // Each parent's months from the database's current one to two months later, as "parent_yYYYYmMM".
    private const string ExpectedMonths =
        """
        SELECT c.relname || to_char(date_trunc('month', now() AT TIME ZONE 'UTC') + make_interval(months => m), '"_y"YYYY"m"MM')
        FROM pg_partitioned_table p JOIN pg_class c ON c.oid = p.partrelid, generate_series(0, 2) m
        WHERE NOT c.relispartition
        """;

    // Every month of every parent.
    private const string Months =
        """
        SELECT child.relname::text FROM pg_inherits i
            JOIN pg_partitioned_table p ON p.partrelid = i.inhparent JOIN pg_class child ON child.oid = i.inhrelid
        """;

    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = TenantId.New();
    private readonly KeyValuePair<string, string?>[] _keys = Instance<CourseContext>.NewRingKeys();

    [Fact]
    public async Task EnsureAheadAsync_CreatesMonthsAhead()
    {
        var database = await NewDatabaseAsync();
        using var maintenance = Maintenance(database);

        await EnsureAheadAsync(maintenance, 2);

        var expected = await MigratorAsync(database, ExpectedMonths);
        expected.Should().NotBeEmpty();
        (await MigratorAsync(database, Months)).Should().Contain(expected);
        Created(maintenance).Should().BeEquivalentTo(expected);
    }

    [Fact]
    public async Task EnsureAheadAsync_Twice_IsIdempotent()
    {
        var database = await NewDatabaseAsync();
        using var first = Maintenance(database);
        await EnsureAheadAsync(first, 2);
        var months = await MigratorAsync(database, Months);
        using var second = Maintenance(database);

        await EnsureAheadAsync(second, 2);

        (await MigratorAsync(database, Months)).Should().BeEquivalentTo(months);
        Created(second).Should().BeEmpty();
    }

    [Fact]
    public async Task EnsureAheadAsync_RunsOnlyTheFunctionAsMaintenance()
    {
        var database = await NewDatabaseAsync();
        using var maintenance = Maintenance(database);
        await AdministratorAsync(
            database,
            "CREATE TABLE public.yaf_test_actors (what text, session_role text, acting_role text)",
            "GRANT INSERT ON public.yaf_test_actors TO PUBLIC",
            """
            CREATE FUNCTION public.yaf_test_create() RETURNS event_trigger LANGUAGE plpgsql AS $$
            BEGIN
                INSERT INTO public.yaf_test_actors SELECT command_tag, session_user, current_user
                    FROM pg_event_trigger_ddl_commands();
            END $$
            """,
            "CREATE EVENT TRIGGER yaf_test_create ON ddl_command_end EXECUTE FUNCTION public.yaf_test_create()");

        await EnsureAheadAsync(maintenance, 2);

        var migrator = new NpgsqlConnectionStringBuilder(database.MigratorConnectionString).Username;
        (await AdministratorAsync(database, "SELECT DISTINCT session_role || ' ' || acting_role FROM public.yaf_test_actors"))
            .Should().Equal($"{database.MaintenanceRole} {migrator}");
        (await AdministratorAsync(database, "SELECT count(*)::text FROM public.yaf_test_actors WHERE what = 'CREATE TABLE'"))
            .Should().Equal(Created(maintenance).Count.ToString(System.Globalization.CultureInfo.InvariantCulture));
        maintenance.Events.Should().BeEmpty();
    }

    [Fact]
    public async Task EnsureAheadAsync_NoMaintenanceConnection_FailsNamingTheKey()
    {
        using var maintenance = new Instance<CourseContext>("Host=localhost;Database=none", _tenant, _keys, new TestClock().TimeProvider);

        var thrown = await Record.ExceptionAsync(() => EnsureAheadAsync(maintenance, 2));

        thrown.Should().BeOfType<InvalidOperationException>().Which.Message.Should().Contain(MaintenanceKey);
        maintenance.Events.Should().BeEmpty();
    }

    // A database with the two logins and the maintenance role, migrated at the start of January 2026 by the migrator of AddYafPostgres.
    private async Task<YafTestDatabase> NewDatabaseAsync()
    {
        var database = await postgres.CreateDatabaseWithRolesAsync($"ahead_{Guid.CreateVersion7():N}").ConfigureAwait(true);
        using var host = Maintenance(database);
        using var scope = host.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IDatabaseMigrator<CourseContext>>().MigrateAsync(_ct).ConfigureAwait(true);
        return database;
    }

    // A host with the maintenance connection, whose logs are collected.
    private Instance<CourseContext> Maintenance(YafTestDatabase database) => new(
        database.RuntimeConnectionString,
        _tenant,
        [
            .. _keys,
            KeyValuePair.Create<string, string?>("ConnectionStrings:courses-migrator", database.MigratorConnectionString),
            KeyValuePair.Create<string, string?>(MaintenanceKey, database.MaintenanceConnectionString),
            KeyValuePair.Create<string, string?>("Postgres:Roles:courses:Runtime", database.RuntimeRole),
            KeyValuePair.Create<string, string?>("Postgres:Roles:courses:Maintenance", database.MaintenanceRole),
        ],
        new TestClock(new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)).TimeProvider,
        services => services.AddLogging(logging => logging.AddFakeLogging()));

    private async Task EnsureAheadAsync(Instance<CourseContext> host, int months)
    {
        using var scope = host.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IPartitionMaintenance>().EnsureAheadAsync(months, _ct).ConfigureAwait(true);
    }

    // The months the host logged as created, with event PartitionCreated.
    private static List<string> Created(Instance<CourseContext> host)
    {
        using var scope = host.CreateScope();
        return [.. scope.ServiceProvider.GetRequiredService<FakeLogCollector>().GetSnapshot()
            .Where(record => record.Id.Id == TelemetryCatalog.PartitionCreated)
            .Select(record => record.GetStructuredStateValue("Partition")!)];
    }

    // As the migrator login, which owns the tables, in one transaction; the first column of the rows.
    private Task<List<string>> MigratorAsync(YafTestDatabase database, string statement)
        => RunAsync(database.MigratorConnectionString, statement);

    // As the container's superuser, in the test database.
    private Task<List<string>> AdministratorAsync(YafTestDatabase database, params string[] statements)
        => RunAsync(
            new NpgsqlConnectionStringBuilder(postgres.ConnectionString)
            {
                Database = new NpgsqlConnectionStringBuilder(database.MigratorConnectionString).Database,
            }.ConnectionString,
            statements);

    private async Task<List<string>> RunAsync(string connectionString, params string[] statements)
    {
        var connection = new NpgsqlConnection(connectionString);
        await using (connection.ConfigureAwait(true))
        {
            await connection.OpenAsync(_ct).ConfigureAwait(true);
            var rows = new List<string>();
            foreach (var statement in statements)
            {
                rows.Clear();
                var batch = new NpgsqlBatch(connection) { BatchCommands = { new NpgsqlBatchCommand(statement) } };
                await using (batch.ConfigureAwait(true))
                {
                    var reader = await batch.ExecuteReaderAsync(_ct).ConfigureAwait(true);
                    await using (reader.ConfigureAwait(true))
                    {
                        while (await reader.ReadAsync(_ct).ConfigureAwait(true))
                        {
                            rows.Add(reader.GetString(0));
                        }
                    }
                }
            }

            return rows;
        }
    }
}
