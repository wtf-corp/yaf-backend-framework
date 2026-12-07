using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Npgsql;

namespace YAF.Persistence.EfCore.PostgreSql.Tenancy;

/// <summary>
/// Grants the runtime role what it needs and nothing more (05 §4 item 3; 09 §1 S5; plan 0018, T34): <c>USAGE</c> on each schema of the
/// model, <c>SELECT, INSERT, UPDATE, DELETE</c> on the tables in it, and the same as default privileges for the tables the migrator's role
/// creates there later; on the migration history table only <c>SELECT</c> (plan 0019, T7); on the append-only tables (05 §4, the runtime
/// row, and <c>yaf_audit_anchor</c>) only <c>INSERT</c> and <c>SELECT</c>, and on their months nothing (plan 0023, T40). The migrator runs it
/// after migrating, as the role that owns the schema.
/// </summary>
/// <remarks>
/// <c>GRANT</c> takes no parameter, so the command texts are constants: the role and the schema go in as parameters of transaction-local
/// settings, and <c>format</c> quotes them as identifiers. A table without a schema of its own is in the connection's current schema.
/// The history table is <c>__ef_migrations_history</c> under <c>AddYafPostgres</c> (05 §9), without a schema, so it is found as EF Core
/// finds it: by the search path of the migrator's connection. Its rights are revoked after each grant, which gave them again.
/// <para>
/// A statement through a partitioned parent checks the parent's privileges and applies the parent's row-level security policy to the rows
/// of its months; a month named directly applies only its own policies, and has none. So the runtime role keeps no privilege on a month,
/// which the grant on all tables and the default privileges gave it, and a month read directly is refused instead of showing every
/// tenant's rows. <c>yaf_create_month</c> revokes them again on each month it creates later. A <c>regclass</c> reaches <c>format</c>
/// through <c>%s</c>: its text is the name quoted as an identifier, with its schema where the search path does not find it.
/// </para>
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
            parent regclass;
            month regclass;
        BEGIN
            EXECUTE format('GRANT USAGE ON SCHEMA %I TO %I', target_schema, runtime_role);
            EXECUTE format('GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA %I TO %I', target_schema, runtime_role);
            EXECUTE format(
                'ALTER DEFAULT PRIVILEGES IN SCHEMA %I GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO %I', target_schema, runtime_role);
            IF to_regclass('__ef_migrations_history') IS NOT NULL THEN
                EXECUTE format('REVOKE INSERT, UPDATE, DELETE ON TABLE __ef_migrations_history FROM %I', runtime_role);
            END IF;
            FOR parent IN
                SELECT c.oid::regclass FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
                WHERE n.nspname = target_schema AND c.relname = ANY (ARRAY['yaf_audit', 'yaf_audit_seals', 'yaf_audit_checkpoints',
                    'yaf_audit_anchor', 'yaf_business_events', 'yaf_security_events'])
            LOOP
                EXECUTE format('REVOKE UPDATE, DELETE ON TABLE %s FROM %I', parent, runtime_role);
                FOR month IN SELECT inhrelid::regclass FROM pg_inherits WHERE inhparent = parent LOOP
                    EXECUTE format('REVOKE ALL ON TABLE %s FROM %I', month, runtime_role);
                END LOOP;
            END LOOP;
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
