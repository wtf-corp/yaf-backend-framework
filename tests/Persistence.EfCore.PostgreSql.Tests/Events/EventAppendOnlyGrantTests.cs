using Npgsql;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using YAF.Testing;
using YAF.Testing.Integration;

namespace Persistence.EfCore.PostgreSql.Tests.Events;

// 05 §4 (row runtime: yaf_business_events, yaf_security_events); 09 §1 S5; 18 §2 amendment 2026-12-04; plan 0023, T75: the runtime role
// only inserts into and reads the event tables, through their parents. It has no privilege on a month, which has no row-level security
// policy of its own, so a month of yaf_business_events named directly is refused instead of showing every tenant's rows. yaf_security_events
// is shared across tenants and has no policy. The migrator's clock is TestClock's, so this month is January 2026.
[Trait("Category", "Docker")]
[Control("S5")]
public sealed class EventAppendOnlyGrantTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private const string BusinessMonth = "yaf_business_events_y2026m01";

    private const string SecurityMonth = "yaf_security_events_y2026m01";

    // A business event of tenant $1 in this month.
    private const string BusinessColumns = "(id, occurred_at, tenant_id, code, data, actor, origin, correlation_id)";

    private const string BusinessValues =
        "(gen_random_uuid(), TIMESTAMPTZ '2026-01-15 00:00:00+00', $1, 'course.published', '{}', 'user:test', 'test', gen_random_uuid())";

    // A security event of tenant $1 in this month.
    private const string SecurityColumns = "(id, occurred_at, type, severity, tenant_id, outcome)";

    private const string SecurityValues =
        "(gen_random_uuid(), TIMESTAMPTZ '2026-01-15 00:00:00+00', 'authz.denied', 'warning', $1, 'failure')";

    private const string Settings =
        "SELECT set_config('yaf.tenant_ids', $1, true), set_config('yaf.bypass_rls', $2, true)";

    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    [Fact]
    public async Task RuntimeRole_SelectsFromBusinessEventMonthDirectly_SeesNoOtherTenant()
    {
        var database = await MigratedDatabase.CreateAsync(postgres, $"eventgrants_{Guid.CreateVersion7():N}", _ct);
        var other = Guid.CreateVersion7();
        await SeedBusinessAsync(database, other);

        var read = () => RuntimeAsync(
            database,
            Guid.CreateVersion7(),
            connection => new($"SELECT count(*)::text FROM {BusinessMonth} WHERE tenant_id = $1", connection)
            {
                Parameters = { new() { Value = other } },
            });

        (await read.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(PostgresErrorCodes.InsufficientPrivilege);
    }

    [Fact]
    public async Task RuntimeRole_UpdatesOrDeletesBusinessEvent_IsRefused()
    {
        var database = await MigratedDatabase.CreateAsync(postgres, $"eventgrants_{Guid.CreateVersion7():N}", _ct);
        var tenant = Guid.CreateVersion7();
        await SeedBusinessAsync(database, tenant);

        var update = () => RuntimeAsync(
            database, tenant, connection => new("UPDATE yaf_business_events SET code = 'course.archived' RETURNING id::text", connection));
        var delete = () => RuntimeAsync(
            database, tenant, connection => new("DELETE FROM yaf_business_events RETURNING id::text", connection));

        (await update.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(PostgresErrorCodes.InsufficientPrivilege);
        (await delete.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(PostgresErrorCodes.InsufficientPrivilege);
    }

    [Fact]
    public async Task RuntimeRole_UpdatesOrDeletesSecurityEvent_IsRefused()
    {
        var database = await MigratedDatabase.CreateAsync(postgres, $"eventgrants_{Guid.CreateVersion7():N}", _ct);
        var tenant = Guid.CreateVersion7();
        await SeedSecurityAsync(database, tenant);

        var update = () => RuntimeAsync(
            database, tenant, connection => new("UPDATE yaf_security_events SET outcome = 'success' RETURNING id::text", connection));
        var delete = () => RuntimeAsync(
            database, tenant, connection => new("DELETE FROM yaf_security_events RETURNING id::text", connection));

        (await update.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(PostgresErrorCodes.InsufficientPrivilege);
        (await delete.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(PostgresErrorCodes.InsufficientPrivilege);
    }

    [Fact]
    public async Task RuntimeRole_ReadsOrInsertsSecurityEventMonthDirectly_IsRefused()
    {
        var database = await MigratedDatabase.CreateAsync(postgres, $"eventgrants_{Guid.CreateVersion7():N}", _ct);
        var tenant = Guid.CreateVersion7();
        await SeedSecurityAsync(database, tenant);

        var read = () => RuntimeAsync(
            database, tenant, connection => new($"SELECT count(*)::text FROM {SecurityMonth}", connection));
        var insert = () => RuntimeAsync(
            database,
            tenant,
            connection => new($"INSERT INTO {SecurityMonth} {SecurityColumns} VALUES {SecurityValues} RETURNING id::text", connection)
            {
                Parameters = { new() { Value = tenant } },
            });

        (await read.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(PostgresErrorCodes.InsufficientPrivilege);
        (await insert.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(PostgresErrorCodes.InsufficientPrivilege);
    }

    [Fact]
    public async Task RuntimeRole_InsertsAndSelectsBusinessEventsThroughTheParent_SeesOnlyItsTenant()
    {
        var database = await MigratedDatabase.CreateAsync(postgres, $"eventgrants_{Guid.CreateVersion7():N}", _ct);
        var tenant = Guid.CreateVersion7();
        await SeedBusinessAsync(database, Guid.CreateVersion7());

        await RuntimeAsync(
            database,
            tenant,
            connection => new($"INSERT INTO yaf_business_events {BusinessColumns} VALUES {BusinessValues} RETURNING id::text", connection)
            {
                Parameters = { new() { Value = tenant } },
            });

        (await RuntimeAsync(database, tenant, connection => new("SELECT tenant_id::text FROM yaf_business_events", connection)))
            .Should().Equal(tenant.ToString());
    }

    [Fact]
    public async Task RuntimeRole_InsertsAndSelectsSecurityEventsThroughTheParent()
    {
        var database = await MigratedDatabase.CreateAsync(postgres, $"eventgrants_{Guid.CreateVersion7():N}", _ct);
        var tenant = Guid.CreateVersion7();

        var inserted = await RuntimeAsync(
            database,
            tenant,
            connection => new($"INSERT INTO yaf_security_events {SecurityColumns} VALUES {SecurityValues} RETURNING id::text", connection)
            {
                Parameters = { new() { Value = tenant } },
            });

        (await RuntimeAsync(
                database,
                tenant,
                connection => new("SELECT id::text FROM yaf_security_events WHERE tenant_id = $1", connection)
                {
                    Parameters = { new() { Value = tenant } },
                }))
            .Should().Equal(inserted);
    }

    // Inserts a business event of the tenant into this month through the parent, as the migrator login past row-level security.
    private Task<List<string>> SeedBusinessAsync(YafTestDatabase database, Guid tenant)
        => RunAsync(
            database.MigratorConnectionString,
            tenant: null,
            bypass: true,
            connection => new($"INSERT INTO yaf_business_events {BusinessColumns} VALUES {BusinessValues} RETURNING id::text", connection)
            {
                Parameters = { new() { Value = tenant } },
            });

    // Inserts a security event of the tenant into this month through the parent, as the migrator login.
    private Task<List<string>> SeedSecurityAsync(YafTestDatabase database, Guid tenant)
        => RunAsync(
            database.MigratorConnectionString,
            tenant: null,
            bypass: true,
            connection => new($"INSERT INTO yaf_security_events {SecurityColumns} VALUES {SecurityValues} RETURNING id::text", connection)
            {
                Parameters = { new() { Value = tenant } },
            });

    // Runs the command as the runtime login, in a transaction of the tenant.
    private Task<List<string>> RuntimeAsync(YafTestDatabase database, Guid tenant, Func<NpgsqlConnection, NpgsqlCommand> create)
        => RunAsync(database.RuntimeConnectionString, tenant, bypass: false, create);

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
