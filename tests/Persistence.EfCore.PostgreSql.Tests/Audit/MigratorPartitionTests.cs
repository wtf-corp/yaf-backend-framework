using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Npgsql;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using YAF.Application.Context;
using YAF.Application.Telemetry;
using YAF.Core.Ids;
using YAF.Persistence.EfCore.Migrator;
using YAF.Persistence.EfCore.PostgreSql;
using YAF.Testing;
using YAF.Testing.Integration;

namespace Persistence.EfCore.PostgreSql.Tests.Audit;

// 05 §9, §7 (retention by partition); plan 0023, Q6: after migrating, the migrator installs the two partition functions, SECURITY DEFINER
// and not executable by PUBLIC, and creates the current and the next month of each partitioned table, logging each month it creates. The
// partitioned parents are read from the catalogue, so the tests hold whichever append-only tables the test model has.
[Trait("Category", "Docker")]
public sealed class MigratorPartitionTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    // The parents: partitioned tables that are no partition themselves.
    private const string Parents =
        """
        SELECT c.relname::text FROM pg_partitioned_table p JOIN pg_class c ON c.oid = p.partrelid
        WHERE NOT c.relispartition ORDER BY 1
        """;

    // Each partition of a parent with its bounds, as "name bounds".
    private const string Months =
        """
        SELECT child.relname || ' ' || pg_get_expr(child.relpartbound, child.oid)
        FROM pg_inherits i
            JOIN pg_partitioned_table p ON p.partrelid = i.inhparent
            JOIN pg_class child ON child.oid = i.inhrelid
        ORDER BY 1
        """;

    // Each partition function as "name:security definer:owner:configuration".
    private const string Functions =
        """
        SELECT p.proname || ':' || p.prosecdef || ':' || pg_get_userbyid(p.proowner) || ':' || array_to_string(p.proconfig, ',')
        FROM pg_proc p WHERE p.proname IN ('yaf_create_month', 'yaf_drop_month') ORDER BY 1
        """;

    // Whether PUBLIC or the runtime role ($1) may execute a partition function, as "name:public:runtime".
    private const string Execute =
        """
        SELECT p.proname || ':'
            || EXISTS (SELECT FROM aclexplode(coalesce(p.proacl, acldefault('f', p.proowner))) a
                WHERE a.grantee = 0 AND a.privilege_type = 'EXECUTE') || ':'
            || has_function_privilege($1, p.oid, 'EXECUTE')
        FROM pg_proc p WHERE p.proname IN ('yaf_create_month', 'yaf_drop_month') ORDER BY 1
        """;

    // An app's table partitioned by range of a timestamp with time zone column, as a table partitioned by month is (#1255).
    private const string AppTable =
        "CREATE TABLE app_readings (id uuid NOT NULL, taken_at timestamptz NOT NULL) PARTITION BY RANGE (taken_at)";

    private static readonly DateTimeOffset s_now = new(2026, 12, 7, 9, 30, 0, TimeSpan.Zero);

    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Migrate_CreatesThisAndNextMonth()
    {
        var database = await postgres.CreateDatabaseWithRolesAsync($"months_{Guid.CreateVersion7():N}");

        await MigrateAsync(database);

        var parents = await QueryAsync(database, connection => new(Parents, connection));
        parents.Should().NotBeEmpty();
        (await QueryAsync(database, connection => new(Months, connection))).Should().BeEquivalentTo(parents.SelectMany(ExpectedMonths));
    }

    [Fact]
    public async Task Migrate_Twice_IsIdempotent()
    {
        var database = await postgres.CreateDatabaseWithRolesAsync($"months_{Guid.CreateVersion7():N}");
        await MigrateAsync(database);
        var first = await QueryAsync(database, connection => new(Months, connection));
        var parents = await QueryAsync(database, connection => new(Parents, connection));
        first.Should().BeEquivalentTo(parents.SelectMany(ExpectedMonths));

        var logs = await MigrateAsync(database);

        (await QueryAsync(database, connection => new(Months, connection))).Should().Equal(first);
        logs.Should().NotContain(record => record.Id.Id == TelemetryCatalog.PartitionCreated);
    }

    [Fact]
    public async Task Migrate_InstallsBothFunctionsAsSecurityDefiner()
    {
        var database = await postgres.CreateDatabaseWithRolesAsync($"months_{Guid.CreateVersion7():N}");
        var migrator = new NpgsqlConnectionStringBuilder(database.MigratorConnectionString).Username;

        await MigrateAsync(database);

        (await QueryAsync(database, connection => new(Functions, connection))).Should().Equal(
            $"yaf_create_month:true:{migrator}:search_path=pg_catalog, pg_temp",
            $"yaf_drop_month:true:{migrator}:search_path=pg_catalog, pg_temp");
    }

    [Fact]
    public async Task Functions_NotExecutableByPublic()
    {
        var database = await postgres.CreateDatabaseWithRolesAsync($"months_{Guid.CreateVersion7():N}");

        await MigrateAsync(database);

        (await QueryAsync(database, connection => new(Execute, connection) { Parameters = { new() { Value = database.RuntimeRole } } }))
            .Should().Equal(
            "yaf_create_month:false:false", "yaf_drop_month:false:false");
    }

    [Fact]
    public async Task CreateMonth_UnknownTable_IsRefused()
    {
        var database = await postgres.CreateDatabaseWithRolesAsync($"months_{Guid.CreateVersion7():N}");
        await MigrateAsync(database);

        var create = () => QueryAsync(
            database, connection => new("SELECT yaf_create_month('courses', DATE '2027-02-01')::text", connection));

        (await create.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(PostgresErrorCodes.InvalidParameterValue);
    }

    [Fact]
    public async Task CreateMonth_AppTableByRange_IsRefused()
    {
        var database = await postgres.CreateDatabaseWithRolesAsync($"months_{Guid.CreateVersion7():N}");
        await MigrateAsync(database);
        await QueryAsync(database, connection => new(AppTable, connection));

        var create = () => QueryAsync(
            database, connection => new("SELECT yaf_create_month('app_readings', DATE '2027-02-01')::text", connection));

        (await create.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(PostgresErrorCodes.InvalidParameterValue);
        (await QueryAsync(database, connection => new(Months, connection)))
            .Should().NotContain(month => month.StartsWith("app_readings", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Migrate_AppTableByRange_CreatesNoMonth()
    {
        var database = await postgres.CreateDatabaseWithRolesAsync($"months_{Guid.CreateVersion7():N}");
        await MigrateAsync(database);
        await QueryAsync(database, connection => new(AppTable, connection));

        var logs = await MigrateAsync(database);

        (await QueryAsync(database, connection => new(Months, connection)))
            .Should().NotContain(month => month.StartsWith("app_readings", StringComparison.Ordinal));
        logs.Should().NotContain(record => record.Id.Id == TelemetryCatalog.PartitionCreated);
    }

    [Fact]
    public async Task Migrate_LogsEachMonthItCreates()
    {
        var database = await postgres.CreateDatabaseWithRolesAsync($"months_{Guid.CreateVersion7():N}");

        var logs = await MigrateAsync(database);

        var parents = await QueryAsync(database, connection => new(Parents, connection));
        logs.Where(record => record.Id.Id == TelemetryCatalog.PartitionCreated)
            .Select(record => $"{record.Level} {record.Id.Name} {record.GetStructuredStateValue("Partition")}")
            .Should().BeEquivalentTo(parents.SelectMany(ExpectedMonths).Select(month => $"Information PartitionCreated {month.Split(' ')[0]}"));
    }

    private static IEnumerable<string> ExpectedMonths(string parent)
        =>
        [
            $"{parent}_y2026m12 FOR VALUES FROM ('2026-12-01 00:00:00+00') TO ('2027-01-01 00:00:00+00')",
            $"{parent}_y2027m01 FOR VALUES FROM ('2027-01-01 00:00:00+00') TO ('2027-02-01 00:00:00+00')",
        ];

    // Migrates with the migrator of AddYafPostgres at s_now and returns what it logged.
    private async Task<IReadOnlyList<FakeLogRecord>> MigrateAsync(YafTestDatabase database)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
        builder.Configuration.AddInMemoryCollection(
        [
            KeyValuePair.Create<string, string?>("ConnectionStrings:courses", database.RuntimeConnectionString),
            KeyValuePair.Create<string, string?>("ConnectionStrings:courses-migrator", database.MigratorConnectionString),
            KeyValuePair.Create<string, string?>("Postgres:Roles:courses:Runtime", database.RuntimeRole),
        ]);
        builder.Logging.AddFakeLogging();
        builder.Services.AddSingleton<IExecutionContextAccessor>(FakeExecutionContext.ForUser(UserId.New(), TenantId.New()));
        builder.Services.AddSingleton(new TestClock(s_now).TimeProvider);
        TestKeys.AddTo(builder);
        builder.AddYafPostgres<CourseContext>("courses");
        var services = builder.Services.BuildServiceProvider();
        await using (services.ConfigureAwait(true))
        {
            await services.GetRequiredService<IDatabaseMigrator<CourseContext>>().MigrateAsync(_ct).ConfigureAwait(true);
            return services.GetRequiredService<FakeLogCollector>().GetSnapshot();
        }
    }

    // Runs the command it creates as the migrator login, in UTC so that bounds read the same everywhere; returns the first column of its
    // rows.
    private async Task<List<string>> QueryAsync(YafTestDatabase database, Func<NpgsqlConnection, NpgsqlCommand> create)
    {
        var connection = new NpgsqlConnection(
            new NpgsqlConnectionStringBuilder(database.MigratorConnectionString) { Timezone = "UTC" }.ConnectionString);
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
