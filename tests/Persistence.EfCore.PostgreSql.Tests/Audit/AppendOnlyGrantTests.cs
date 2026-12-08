using Npgsql;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using YAF.Testing;
using YAF.Testing.Integration;

namespace Persistence.EfCore.PostgreSql.Tests.Audit;

// 05 §4 (row runtime), §7; 09 §1 S5; plan 0023, T40: the runtime role only inserts into and reads the append-only tables, through their
// parents, whose row-level security policy covers the rows of every month. It has no privilege on a month, which has no policy of its own,
// so a month named directly is refused instead of showing every tenant's rows. The migrator's clock is TestClock's, so this month is
// January 2026.
[Trait("Category", "Docker")]
[Control("S5")]
public sealed class AppendOnlyGrantTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private const string Month = "yaf_audit_y2026m01";

    // An audit row of tenant $1 in this month.
    private const string AuditColumns =
        "(id, occurred_at, tenant_id, actor, origin, correlation_id, entity, entity_id, operation, changes)";

    private const string AuditValues =
        "(gen_random_uuid(), TIMESTAMPTZ '2026-01-15 00:00:00+00', $1, 'user:test', 'test', gen_random_uuid(), 'Course', "
        + "gen_random_uuid(), 'insert', '{}')";

    private const string Settings =
        "SELECT set_config('yaf.tenant_ids', $1, true), set_config('yaf.bypass_rls', $2, true)";

    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    [Fact]
    public async Task RuntimeRole_SelectsFromMonthDirectly_SeesNoOtherTenant()
    {
        var database = await MigratedDatabase.CreateAsync(postgres, $"appendonly_{Guid.CreateVersion7():N}", _ct);
        var other = Guid.CreateVersion7();
        await SeedAsync(database, other);

        var read = () => RuntimeAsync(
            database,
            Guid.CreateVersion7(),
            connection => new($"SELECT count(*)::text FROM {Month} WHERE tenant_id = $1", connection)
            {
                Parameters = { new() { Value = other } },
            });

        (await read.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(PostgresErrorCodes.InsufficientPrivilege);
    }

    [Fact]
    public async Task RuntimeRole_UpdatesAuditRow_IsRefused()
    {
        var database = await MigratedDatabase.CreateAsync(postgres, $"appendonly_{Guid.CreateVersion7():N}", _ct);
        var tenant = Guid.CreateVersion7();
        await SeedAsync(database, tenant);

        var update = () => RuntimeAsync(
            database, tenant, connection => new("UPDATE yaf_audit SET operation = 'delete' RETURNING id::text", connection));

        (await update.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(PostgresErrorCodes.InsufficientPrivilege);
    }

    [Fact]
    public async Task RuntimeRole_DeletesAuditRow_IsRefused()
    {
        var database = await MigratedDatabase.CreateAsync(postgres, $"appendonly_{Guid.CreateVersion7():N}", _ct);
        var tenant = Guid.CreateVersion7();
        await SeedAsync(database, tenant);

        var delete = () => RuntimeAsync(database, tenant, connection => new("DELETE FROM yaf_audit RETURNING id::text", connection));

        (await delete.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(PostgresErrorCodes.InsufficientPrivilege);
    }

    [Fact]
    public async Task RuntimeRole_UpdatesPartitionDirectly_IsRefused()
    {
        var database = await MigratedDatabase.CreateAsync(postgres, $"appendonly_{Guid.CreateVersion7():N}", _ct);
        var tenant = Guid.CreateVersion7();
        await SeedAsync(database, tenant);

        var update = () => RuntimeAsync(
            database, tenant, connection => new($"UPDATE {Month} SET operation = 'delete' RETURNING id::text", connection));

        (await update.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(PostgresErrorCodes.InsufficientPrivilege);
    }

    [Fact]
    public async Task RuntimeRole_InsertsIntoMonthDirectly_IsRefused()
    {
        var database = await MigratedDatabase.CreateAsync(postgres, $"appendonly_{Guid.CreateVersion7():N}", _ct);
        var tenant = Guid.CreateVersion7();

        var insert = () => RuntimeAsync(
            database,
            tenant,
            connection => new($"INSERT INTO {Month} {AuditColumns} VALUES {AuditValues} RETURNING id::text", connection)
            {
                Parameters = { new() { Value = tenant } },
            });

        (await insert.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(PostgresErrorCodes.InsufficientPrivilege);
    }

    // The grant on all tables and the default privileges gave the runtime role DELETE on a month, which the grants revoke; TRUNCATE it never
    // had, so that statement stays a regression guard only.
    [Fact]
    public async Task RuntimeRole_DeletesFromOrTruncatesMonth_IsRefused()
    {
        var database = await MigratedDatabase.CreateAsync(postgres, $"appendonly_{Guid.CreateVersion7():N}", _ct);
        var tenant = Guid.CreateVersion7();
        await SeedAsync(database, tenant);

        var delete = () => RuntimeAsync(database, tenant, connection => new($"DELETE FROM {Month} RETURNING id::text", connection));
        var truncate = () => RuntimeAsync(database, tenant, connection => new($"TRUNCATE {Month}", connection));

        (await delete.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(PostgresErrorCodes.InsufficientPrivilege);
        (await truncate.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(PostgresErrorCodes.InsufficientPrivilege);
    }

    [Fact]
    public async Task NextMonthCreatedLater_HasNoRuntimePrivilegeEither()
    {
        var database = await MigratedDatabase.CreateAsync(postgres, $"appendonly_{Guid.CreateVersion7():N}", _ct);

        await MigratorAsync(database, connection => new("SELECT yaf_create_month('yaf_audit', DATE '2026-03-01')", connection));

        (await MigratorAsync(
                database,
                connection => new(
                    """
                    SELECT has_table_privilege($1, 'yaf_audit_y2026m03', 'SELECT, INSERT, UPDATE, DELETE, TRUNCATE, REFERENCES, TRIGGER')::text
                        || ':' || EXISTS (SELECT FROM pg_class c, aclexplode(c.relacl) a
                            WHERE c.oid = 'yaf_audit_y2026m03'::regclass AND a.grantee <> c.relowner)::text
                    """,
                    connection)
                {
                    Parameters = { new() { Value = database.RuntimeRole } },
                }))
            .Should().Equal("false:false");
    }

    [Fact]
    public async Task RuntimeRole_InsertsAndSelectsThroughTheParent_SeesOnlyItsTenant()
    {
        var database = await MigratedDatabase.CreateAsync(postgres, $"appendonly_{Guid.CreateVersion7():N}", _ct);
        var tenant = Guid.CreateVersion7();
        await SeedAsync(database, Guid.CreateVersion7());

        await RuntimeAsync(
            database,
            tenant,
            connection => new($"INSERT INTO yaf_audit {AuditColumns} VALUES {AuditValues} RETURNING id::text", connection)
            {
                Parameters = { new() { Value = tenant } },
            });

        (await RuntimeAsync(database, tenant, connection => new("SELECT tenant_id::text FROM yaf_audit", connection)))
            .Should().Equal(tenant.ToString());
    }

    [Fact]
    public async Task BusinessTables_KeepTheirDml()
    {
        var database = await MigratedDatabase.CreateAsync(postgres, $"appendonly_{Guid.CreateVersion7():N}", _ct);

        var privileges = await RuntimeAsync(
            database,
            Guid.CreateVersion7(),
            connection => new(
                """
                SELECT u.privilege || ':' || has_table_privilege(current_user, 'courses', u.privilege)::text
                FROM unnest(ARRAY['SELECT', 'INSERT', 'UPDATE', 'DELETE']) WITH ORDINALITY AS u(privilege, position)
                ORDER BY u.position
                """,
                connection));

        privileges.Should().Equal("SELECT:true", "INSERT:true", "UPDATE:true", "DELETE:true");
    }

    // Inserts an audit row of the tenant into this month through the parent, as the migrator login past row-level security.
    private Task<List<string>> SeedAsync(YafTestDatabase database, Guid tenant)
        => RunAsync(
            database.MigratorConnectionString,
            tenant: null,
            bypass: true,
            connection => new($"INSERT INTO yaf_audit {AuditColumns} VALUES {AuditValues} RETURNING id::text", connection)
            {
                Parameters = { new() { Value = tenant } },
            });

    // Runs the command as the runtime login, in a transaction of the tenant.
    private Task<List<string>> RuntimeAsync(YafTestDatabase database, Guid tenant, Func<NpgsqlConnection, NpgsqlCommand> create)
        => RunAsync(database.RuntimeConnectionString, tenant, bypass: false, create);

    // Runs the command as the migrator login, which owns the tables, under row-level security and in no tenant.
    private Task<List<string>> MigratorAsync(YafTestDatabase database, Func<NpgsqlConnection, NpgsqlCommand> create)
        => RunAsync(database.MigratorConnectionString, tenant: null, bypass: false, create);

    // Runs the command it creates in one transaction with the tenant settings, outside any context so that no interceptor changes it;
    // returns the first column of its rows.
    private async Task<List<string>> RunAsync(
        string connectionString, Guid? tenant, bool bypass, Func<NpgsqlConnection, NpgsqlCommand> create)
    {
        var connection = new NpgsqlConnection(connectionString);
        await using (connection.ConfigureAwait(true))
        {
            await connection.OpenAsync(_ct).ConfigureAwait(true);
            var transaction = await connection.BeginTransactionAsync(_ct).ConfigureAwait(true);
            await using (transaction.ConfigureAwait(true))
            {
                var settings = new NpgsqlCommand(Settings, connection, transaction)
                {
                    Parameters = { new() { Value = tenant?.ToString() ?? string.Empty }, new() { Value = bypass ? "on" : "off" } },
                };
                await using (settings.ConfigureAwait(true))
                {
                    await settings.ExecuteNonQueryAsync(_ct).ConfigureAwait(true);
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
