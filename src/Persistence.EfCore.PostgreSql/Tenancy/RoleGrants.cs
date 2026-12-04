using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Npgsql;

namespace YAF.Persistence.EfCore.PostgreSql.Tenancy;

/// <summary>
/// Grants the runtime role what it needs and nothing more (05 §4 item 3; 09 §1 S5; plan 0018, T34): <c>USAGE</c> on each schema of the
/// model, <c>SELECT, INSERT, UPDATE, DELETE</c> on the tables in it, and the same as default privileges for the tables the migrator's role
/// creates there later; on the migration history table only <c>SELECT</c> (plan 0019, T7). The migrator runs it after migrating, as the
/// role that owns the schema.
/// </summary>
/// <remarks>
/// <c>GRANT</c> takes no parameter, so the command texts are constants: the role and the schema go in as parameters of transaction-local
/// settings, and <c>format</c> quotes them as identifiers. A table without a schema of its own is in the connection's current schema.
/// The history table is <c>__ef_migrations_history</c> under <c>AddYafPostgres</c> (05 §9), without a schema, so it is found as EF Core
/// finds it: by the search path of the migrator's connection. Its rights are revoked after each grant, which gave them again.
/// </remarks>
internal static class RoleGrants
{
    private const string Settings =
        "SELECT set_config('yaf_migrator.runtime_role', $1, true), set_config('yaf_migrator.schema', $2, true)";

    private const string Grant =
        """
        DO $$
        DECLARE
            runtime_role text := current_setting('yaf_migrator.runtime_role');
            target_schema text := coalesce(nullif(current_setting('yaf_migrator.schema'), ''), current_schema());
        BEGIN
            EXECUTE format('GRANT USAGE ON SCHEMA %I TO %I', target_schema, runtime_role);
            EXECUTE format('GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA %I TO %I', target_schema, runtime_role);
            EXECUTE format(
                'ALTER DEFAULT PRIVILEGES IN SCHEMA %I GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO %I', target_schema, runtime_role);
            IF to_regclass('__ef_migrations_history') IS NOT NULL THEN
                EXECUTE format('REVOKE INSERT, UPDATE, DELETE ON TABLE __ef_migrations_history FROM %I', runtime_role);
            END IF;
        END $$
        """;

    // In one transaction, so that the runtime role gets all of its grants or none.
    public static async Task GrantAsync(NpgsqlConnection connection, IModel model, string runtimeRole, CancellationToken ct)
    {
        var transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        await using (transaction.ConfigureAwait(false))
        {
            foreach (var schema in model.GetEntityTypes().Where(type => type.GetTableName() is not null)
                .Select(type => type.GetSchema() ?? string.Empty).Distinct(StringComparer.Ordinal))
            {
                var settings = new NpgsqlCommand(Settings, connection, transaction)
                {
                    Parameters = { new() { Value = runtimeRole }, new() { Value = schema } },
                };
                await using (settings.ConfigureAwait(false))
                {
                    await settings.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                }

                var grant = new NpgsqlCommand(Grant, connection, transaction);
                await using (grant.ConfigureAwait(false))
                {
                    await grant.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                }
            }

            await transaction.CommitAsync(ct).ConfigureAwait(false);
        }
    }
}
