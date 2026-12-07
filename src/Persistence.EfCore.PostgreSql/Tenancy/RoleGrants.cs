using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Npgsql;

namespace YAF.Persistence.EfCore.PostgreSql.Tenancy;

/// <summary>
/// Grants the runtime role what it needs and nothing more (05 §4 item 3; 09 §1 S5; plan 0018, T34): <c>USAGE</c> on each schema of the
/// model, <c>SELECT, INSERT, UPDATE, DELETE</c> on the tables in it, and the same as default privileges for the tables the migrator's role
/// creates there later; on the migration history table only <c>SELECT</c> (plan 0019, T7); on the append-only tables (05 §4, the runtime
/// row, and <c>yaf_audit_anchor</c>) only <c>INSERT</c> and <c>SELECT</c>, and on their months nothing (plan 0023, T40). It grants the
/// maintenance role (05 §4, the maintenance row; plan 0023, T42, Q6) <c>CONNECT</c> on the database, <c>USAGE</c> on each schema of the model
/// and on the schema of the partition functions, and <c>EXECUTE</c> on <c>yaf_create_month</c> and <c>yaf_drop_month</c>, and nothing else.
/// The migrator runs it after migrating and installing the partition functions, as the role that owns the schema.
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

    // The maintenance role as pg_roles has it, the tables it owns anywhere in the database, and the tables of the given schemas (an empty
    // name is the current schema) on which it has any privilege, also through a role it is a member of. Each list is empty when there is
    // none.
    private const string MaintenanceCheck =
        """
        SELECT r.rolsuper, r.rolbypassrls,
            coalesce((SELECT string_agg(c.oid::regclass::text, ', ' ORDER BY c.oid::regclass::text)
                FROM pg_class c WHERE c.relowner = r.oid AND c.relkind IN ('r', 'p')), ''),
            coalesce((SELECT string_agg(c.oid::regclass::text, ', ' ORDER BY c.oid::regclass::text)
                FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
                WHERE c.relkind IN ('r', 'p')
                    AND n.nspname IN (SELECT coalesce(nullif(s, ''), current_schema()) FROM unnest($2::text[]) s)
                    AND has_table_privilege(r.oid, c.oid, 'SELECT, INSERT, UPDATE, DELETE, TRUNCATE, REFERENCES, TRIGGER')), '')
        FROM pg_roles r WHERE r.rolname = $1
        """;

    private const string MaintenanceSettings =
        "SELECT set_config('yaf_migrator.maintenance_role', $1, true), set_config('yaf_migrator.schema', $2, true)";

    // The functions are where the migrator installed them, in its current schema, which the schemas granted on include.
    private const string MaintenanceGrant =
        """
        DO $$
        DECLARE
            maintenance_role text := current_setting('yaf_migrator.maintenance_role');
            target_schema text := coalesce(nullif(current_setting('yaf_migrator.schema'), ''), current_schema());
        BEGIN
            EXECUTE format('GRANT CONNECT ON DATABASE %I TO %I', current_database(), maintenance_role);
            EXECUTE format('GRANT USAGE ON SCHEMA %I TO %I', target_schema, maintenance_role);
            EXECUTE format(
                'GRANT EXECUTE ON FUNCTION yaf_create_month(regclass, date), yaf_drop_month(regclass, date) TO %I', maintenance_role);
        END $$
        """;

    // In one transaction, so that the runtime role gets all of its grants or none.
    public static async Task GrantAsync(NpgsqlConnection connection, IModel model, string runtimeRole, CancellationToken ct)
    {
        var transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        await using (transaction.ConfigureAwait(false))
        {
            foreach (var schema in Schemas(model))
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

    /// <summary>
    /// Checks the maintenance role, then grants it the partition functions, in one transaction: it gets all of its grants or none.
    /// </summary>
    /// <param name="connection">An open connection as the migrator role, after the partition functions are installed.</param>
    /// <param name="model">The model whose schemas are granted on and whose tables the role must have no privilege on.</param>
    /// <param name="maintenanceRole">The role named by <paramref name="roleKey"/>.</param>
    /// <param name="roleKey">The configuration key that names the role, for the messages.</param>
    /// <param name="ct">Cancels the work; nothing is granted then.</param>
    /// <exception cref="InvalidOperationException">The role does not exist, is a superuser, has <c>BYPASSRLS</c>, owns a table or has a
    /// privilege on a table of the model's schemas; the message names the key and the tables.</exception>
    public static async Task GrantMaintenanceAsync(
        NpgsqlConnection connection, IModel model, string maintenanceRole, string roleKey, CancellationToken ct)
    {
        string[] schemas = [.. Schemas(model).Append(string.Empty).Distinct(StringComparer.Ordinal)];
        var transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        await using (transaction.ConfigureAwait(false))
        {
            var check = new NpgsqlCommand(MaintenanceCheck, connection, transaction)
            {
                Parameters = { new() { Value = maintenanceRole }, new() { Value = schemas } },
            };
            await using (check.ConfigureAwait(false))
            {
                var reader = await check.ExecuteReaderAsync(ct).ConfigureAwait(false);
                await using (reader.ConfigureAwait(false))
                {
                    var problem = !await reader.ReadAsync(ct).ConfigureAwait(false) ? "does not exist"
                        : reader.GetBoolean(0) ? "is a superuser"
                        : reader.GetBoolean(1) ? "has BYPASSRLS"
                        : reader.GetString(2) is { Length: > 0 } owned ? $"owns the tables {owned}"
                        : reader.GetString(3) is { Length: > 0 } granted ? $"has privileges on the tables {granted}"
                        : null;
                    if (problem is not null)
                    {
                        throw new InvalidOperationException(
                            $"{roleKey} names the role '{maintenanceRole}', which {problem}: the maintenance role may only run the partition "
                            + "functions.");
                    }
                }
            }

            foreach (var schema in schemas)
            {
                var settings = new NpgsqlCommand(MaintenanceSettings, connection, transaction)
                {
                    Parameters = { new() { Value = maintenanceRole }, new() { Value = schema } },
                };
                await using (settings.ConfigureAwait(false))
                {
                    await settings.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                }

                var grant = new NpgsqlCommand(MaintenanceGrant, connection, transaction);
                await using (grant.ConfigureAwait(false))
                {
                    await grant.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                }
            }

            await transaction.CommitAsync(ct).ConfigureAwait(false);
        }
    }

    // The schemas of the model's tables; an empty name is the connection's current schema.
    private static IEnumerable<string> Schemas(IModel model)
        => model.GetEntityTypes().Where(type => type.GetTableName() is not null)
            .Select(type => type.GetSchema() ?? string.Empty).Distinct(StringComparer.Ordinal);
}
