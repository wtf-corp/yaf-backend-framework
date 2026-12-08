using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Persistence.EfCore;
using YAF.Persistence.EfCore.Audit;
using YAF.Persistence.EfCore.PostgreSql;
using YAF.Persistence.EfCore.PostgreSql.Audit;
using YAF.Testing;
using YAF.Testing.Integration;

namespace Persistence.EfCore.PostgreSql.Tests.Audit;

// 05 §7 (retention by partition), §9; research §2; Q7: a migration turns the append-only table its CreateTable just made into one partitioned
// by range of month, keeping what the model declared, and the audit row's xact_id defaults to the writing transaction's id. Each test
// builds its migration's operations, from the audit model of AddYafPostgres or by hand, and runs them as the migrator login in a database
// of its own.
[Trait("Category", "Docker")]
public sealed class MonthlyPartitionTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private const string Provider = "Npgsql.EntityFrameworkCore.PostgreSQL";

    private const string ColumnsKeyAndIndexes = """
        SELECT 'column ' || a.attname || ' ' || format_type(a.atttypid, a.atttypmod) || ' ' || a.attnotnull || ' '
                   || coalesce(pg_get_expr(d.adbin, d.adrelid), '') AS line
            FROM pg_attribute a LEFT JOIN pg_attrdef d ON d.adrelid = a.attrelid AND d.adnum = a.attnum
            WHERE a.attrelid = @table::regclass AND a.attnum > 0 AND NOT a.attisdropped
        UNION ALL
        SELECT 'constraint ' || conname || ' ' || pg_get_constraintdef(oid) FROM pg_constraint WHERE conrelid = @table::regclass
        UNION ALL
        SELECT 'index ' || c.relname || ' ' || replace(pg_get_indexdef(i.indexrelid), ' ON ONLY ', ' ON ')
            FROM pg_index i JOIN pg_class c ON c.oid = i.indexrelid WHERE i.indrelid = @table::regclass
        ORDER BY line
        """;

    // The table's kind, its comment and its columns' comments; a missing comment reads "none".
    private const string Comments = """
        SELECT 'kind ' || relkind::text AS line FROM pg_class WHERE oid = @table::regclass
        UNION ALL
        SELECT 'table ' || coalesce(obj_description(@table::regclass, 'pg_class'), 'none')
        UNION ALL
        SELECT 'column ' || a.attname || ' ' || coalesce(col_description(a.attrelid, a.attnum), 'none')
            FROM pg_attribute a WHERE a.attrelid = @table::regclass AND a.attnum > 0 AND NOT a.attisdropped
        ORDER BY line
        """;

    private const string December =
        "CREATE TABLE yaf_audit_y2026m12 PARTITION OF yaf_audit FOR VALUES FROM ('2026-12-01 00:00+00') TO ('2027-01-01 00:00+00')";

    private const string InsertInDecember =
        "INSERT INTO yaf_audit (id, tenant_id, occurred_at, actor, origin, correlation_id, entity, entity_id, operation, changes)"
        + " VALUES (gen_random_uuid(), gen_random_uuid(), '2026-12-15 09:30+00', 'user:0001', 'test', gen_random_uuid(), 'Course',"
        + " gen_random_uuid(), 'insert', '{}')";

    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = TenantId.New();

    [Fact]
    public async Task PartitionYafTableByMonth_TableIsPartitionedByRange()
    {
        var database = await postgres.CreateDatabaseWithRolesAsync($"months_{Guid.CreateVersion7():N}");

        await MigrateAuditModelAsync(database);

        (await QueryAsync(database, connection => new("SELECT pg_get_partkeydef('yaf_audit'::regclass)", connection))).Should().Equal("RANGE (occurred_at)");
        (await QueryAsync(database, connection => new("SELECT pg_get_partkeydef('yaf_audit_seals'::regclass)", connection))).Should().Equal("RANGE (occurred_at)");
    }

    [Fact]
    public async Task PartitionYafTableByMonth_RowGetsItsTransactionId()
    {
        var database = await postgres.CreateDatabaseWithRolesAsync($"months_{Guid.CreateVersion7():N}");
        await MigrateAuditModelAsync(database);
        await QueryAsync(database, connection => new(December, connection));
        await using var services = Services(database);
        using var scope = services.CreateScope();
        await using var context = Context(scope);
        var row = Row(new DateTimeOffset(2026, 12, 15, 9, 30, 0, TimeSpan.Zero));

        context.AuditRows.Add(row);
        await context.SaveChangesAsync(_ct);

        // xmin is the 32-bit id of the inserting transaction; a new cluster is in epoch 0, where the 64-bit id has the same value.
        (await QueryAsync(database, connection => new("SELECT xact_id::text || ' ' || xmin::text FROM yaf_audit", connection)))
            .Should().Equal($"{row.XactId} {row.XactId}");
    }

    [Fact]
    public async Task PartitionYafTableByMonth_KeepsColumnsKeyAndIndexes()
    {
        var database = await postgres.CreateDatabaseWithRolesAsync($"months_{Guid.CreateVersion7():N}");
        var migration = new MigrationBuilder(Provider);
        Notes(migration, "plain");
        Notes(migration, "parted");

        migration.PartitionYafTableByMonth("parted", "occurred_at");
        await RunAsync(database, migration);

        (await QueryAsync(database, connection => new("SELECT relkind::text FROM pg_class WHERE relname = 'parted'", connection))).Should().Equal("p");
        (await DescribeAsync(database, "parted")).Should().Equal(await DescribeAsync(database, "plain"));
    }

    [Fact]
    public async Task Partition_KeepsTableAndColumnComments()
    {
        var database = await postgres.CreateDatabaseWithRolesAsync($"months_{Guid.CreateVersion7():N}");
        var migration = new MigrationBuilder(Provider);
        migration.CreateTable(
            name: "commented",
            columns: columns => new
            {
                Id = columns.Column<Guid>(type: "uuid", name: "id", nullable: false, comment: "The note's id."),
                OccurredAt = columns.Column<DateTimeOffset>(
                    type: "timestamp with time zone", name: "occurred_at", nullable: false, comment: "When the note was taken."),
            },
            constraints: notes => notes.PrimaryKey("PK_commented", note => new { note.Id, note.OccurredAt }),
            comment: "Notes, one per change.");

        migration.PartitionYafTableByMonth("commented", "occurred_at");
        await RunAsync(database, migration);

        (await QueryAsync(database, connection => new(Comments, connection) { Parameters = { new("table", "commented") } }))
            .Should().Equal("column id The note's id.", "column occurred_at When the note was taken.", "kind p", "table Notes, one per change.");
    }

    [Fact]
    public async Task RowWithoutAMonth_IsRefused()
    {
        var database = await postgres.CreateDatabaseWithRolesAsync($"months_{Guid.CreateVersion7():N}");
        await MigrateAuditModelAsync(database);

        var insert = () => QueryAsync(database, connection => new(InsertInDecember, connection));

        (await insert.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(PostgresErrorCodes.CheckViolation);
    }

    [Fact]
    public void PartitionYafTableByMonth_WithoutColumn_Throws()
    {
        var migration = new MigrationBuilder(Provider);

        var act = () => migration.PartitionYafTableByMonth("yaf_audit", " ");

        act.Should().Throw<ArgumentException>();
    }

    // The operations dotnet ef would write for the audit tables of the model, each partitioned table followed by its helper.
    private async Task MigrateAuditModelAsync(YafTestDatabase database)
    {
        var services = Services(database);
        await using var disposeServices = services.ConfigureAwait(true);
        using var scope = services.CreateScope();
        var context = Context(scope);
        await using var disposeContext = context.ConfigureAwait(true);
        var migration = new MigrationBuilder(Provider);
        migration.Operations.AddRange(context.GetService<IMigrationsModelDiffer>()
            .GetDifferences(null, context.GetService<IDesignTimeModel>().Model.GetRelationalModel()));
        migration.PartitionYafTableByMonth("yaf_audit", "occurred_at");
        migration.PartitionYafTableByMonth("yaf_audit_seals", "occurred_at");
        await RunAsync(database, migration).ConfigureAwait(true);
    }

    // A table with a default, a nullable column, a key that holds the partition column and two indexes, as a migration creates it.
    private static void Notes(MigrationBuilder migration, string table)
    {
        migration.CreateTable(
            name: table,
            columns: columns => new
            {
                Id = columns.Column<Guid>(type: "uuid", name: "id", nullable: false),
                OccurredAt = columns.Column<DateTimeOffset>(type: "timestamp with time zone", name: "occurred_at", nullable: false),
                Code = columns.Column<string>(type: "character varying(20)", name: "code", maxLength: 20, nullable: false),
                Note = columns.Column<string>(type: "character varying(200)", name: "note", maxLength: 200, nullable: true),
                Revision = columns.Column<int>(type: "integer", name: "revision", nullable: false, defaultValueSql: "1"),
            },
            constraints: notes => notes.PrimaryKey($"PK_{table}", note => new { note.Id, note.OccurredAt }));
        migration.CreateIndex($"IX_{table}_code", table, "code");
        migration.CreateIndex($"IX_{table}_code_occurred_at", table, ["code", "occurred_at"], unique: true);
    }

    private async Task RunAsync(YafTestDatabase database, MigrationBuilder migration)
    {
        var services = Services(database);
        await using var disposeServices = services.ConfigureAwait(true);
        using var scope = services.CreateScope();
        var context = Context(scope);
        await using var disposeContext = context.ConfigureAwait(true);
        var transaction = await context.Database.BeginTransactionAsync(_ct).ConfigureAwait(true);
        await using var disposeTransaction = transaction.ConfigureAwait(true);
        foreach (var command in context.GetService<IMigrationsSqlGenerator>().Generate(migration.Operations, context.Model))
        {
            await command.ExecuteNonQueryAsync(context.GetService<IRelationalConnection>(), cancellationToken: _ct).ConfigureAwait(true);
        }

        await transaction.CommitAsync(_ct).ConfigureAwait(true);
    }

    // The table's columns, constraints and indexes, with its name written as "t".
    private async Task<List<string>> DescribeAsync(YafTestDatabase database, string table)
    {
        var lines = await QueryAsync(
            database,
            connection => new(ColumnsKeyAndIndexes, connection) { Parameters = { new("table", table) } }).ConfigureAwait(true);
        return [.. lines.Select(line => line.Replace(table, "t", StringComparison.Ordinal))];
    }

    // Runs one statement as the migrator login and returns the first column of its rows.
    private async Task<List<string>> QueryAsync(YafTestDatabase database, Func<NpgsqlConnection, NpgsqlCommand> create)
    {
        var connection = new NpgsqlConnection(database.MigratorConnectionString);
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

    private AuditRow Row(DateTimeOffset occurredAt) => new()
    {
        Id = Guid.CreateVersion7(),
        TenantId = _tenant.Value,
        OccurredAt = occurredAt,
        Actor = "user:0001",
        Origin = "test",
        CorrelationId = Guid.CreateVersion7(),
        Entity = "Course",
        EntityId = Guid.CreateVersion7(),
        Operation = "insert",
    };

    private ServiceProvider Services(YafTestDatabase database)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
        builder.Configuration.AddInMemoryCollection([KeyValuePair.Create<string, string?>("ConnectionStrings:audit", database.MigratorConnectionString)]);
        builder.Services.AddSingleton<IExecutionContextAccessor>(FakeExecutionContext.ForUser(UserId.New(), _tenant));
        builder.Services.AddSingleton(new TestClock().TimeProvider);
        builder.AddYafPostgres<AuditContext>("audit");
        return builder.Services.BuildServiceProvider();
    }

    private static AuditContext Context(IServiceScope scope)
        => new(
            scope.ServiceProvider.GetRequiredService<DbContextOptions<AuditContext>>(),
            scope.ServiceProvider.GetRequiredService<IYafDbContextServices>());

    // No migration of its own: each test builds the operations of its tables.
    private sealed class AuditContext(DbContextOptions<AuditContext> options, IYafDbContextServices services)
        : YafDbContext(options, services), IAuditDbContext
    {
        public DbSet<AuditRow> AuditRows => Set<AuditRow>();

        public DbSet<AuditSealRow> AuditSeals => Set<AuditSealRow>();

        public DbSet<AuditCheckpointRow> AuditCheckpoints => Set<AuditCheckpointRow>();

        public DbSet<AuditAnchorRow> AuditAnchors => Set<AuditAnchorRow>();

        protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.ApplyYafModel(this);
    }
}
