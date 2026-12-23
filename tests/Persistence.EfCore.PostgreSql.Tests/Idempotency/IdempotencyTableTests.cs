using Npgsql;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using YAF.Testing;
using YAF.Testing.Integration;
using YAF.Testing.Integration.Security;

namespace Persistence.EfCore.PostgreSql.Tests.Idempotency;

// 05 §4, §9; plan 0038 (T13): the migration CourseIdempotency creates yaf_idempotency under the policy yaf_tenant. The rows are written as
// the migrator with the bypass and read as the runtime login, with SQL of their own outside any context, so that no interceptor sends a
// setting.
[Trait("Category", "Docker")]
[Control("S4")]
public sealed class IdempotencyTableTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private const string Insert =
        "INSERT INTO yaf_idempotency (tenant_id, key, request_name, payload_hash, classification, created_at, expires_at) "
        + "VALUES ($1, 'key-1', 'tests.enrol', '\\x00', 'Public', now(), now() + interval '1 day') RETURNING key";

    private const string Select = "SELECT key FROM yaf_idempotency";

    private const string Settings = "SELECT set_config('yaf.tenant_ids', $1, true), set_config('yaf.bypass_rls', $2, true)";

    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Rows_OfAnotherTenant_AreInvisible()
    {
        var database = await MigratedDatabase.CreateAsync(postgres, $"idempotency_{Guid.CreateVersion7():N}", _ct);
        var (owner, other) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await RunAsync(database.MigratorConnectionString, owner, bypass: true, InsertRow, withTenant: true);

        (await RunAsync(database.RuntimeConnectionString, other, bypass: false, SelectRows)).Should().BeEmpty();
        (await RunAsync(database.RuntimeConnectionString, owner, bypass: false, SelectRows)).Should().Equal("key-1");
    }

    [Fact]
    public async Task AllTenantTables_AreProtected()
    {
        var database = await MigratedDatabase.CreateAsync(postgres, $"idempotency_{Guid.CreateVersion7():N}", _ct);
        using var factory = new CourseContextFactory(database.RuntimeConnectionString);
        await using var context = factory.CreateDbContext([]);

        await RowLevelSecurityAssert.AllTenantTablesProtectedAsync(context, _ct);
    }

    private static NpgsqlCommand InsertRow(NpgsqlConnection connection) => new(Insert, connection);

    private static NpgsqlCommand SelectRows(NpgsqlConnection connection) => new(Select, connection);

    // Runs the command it creates in one transaction with the tenant settings, past EF Core, with the tenant as its parameter $1 if asked.
    // Returns the first column of its rows.
    private async Task<List<string>> RunAsync(
        string connectionString, Guid tenant, bool bypass, Func<NpgsqlConnection, NpgsqlCommand> create, bool withTenant = false)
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
                    Parameters = { new() { Value = tenant.ToString() }, new() { Value = bypass ? "on" : "off" } },
                };
                await using (settings.ConfigureAwait(true))
                {
                    await settings.ExecuteNonQueryAsync(_ct).ConfigureAwait(true);
                }

                var rows = new List<string>();
                var command = create(connection);
                await using (command.ConfigureAwait(true))
                {
                    if (withTenant)
                    {
                        command.Parameters.Add(new() { Value = tenant });
                    }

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
