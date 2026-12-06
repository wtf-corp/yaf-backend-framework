using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.Logging;
using Npgsql;
using YAF.Application.Telemetry;
using YAF.Domain.Mementos;

namespace YAF.Persistence.EfCore.PostgreSql.Tenancy;

/// <summary>
/// Refuses a database whose tenant isolation the runtime role could get past (05 §4 item 3, §9; 09 §1 S3, S5; plan 0018, T75): the runtime
/// role must exist, be no superuser, have no <c>BYPASSRLS</c> and own no table, and every tenant-owned table of the model must have
/// row-level security enabled and forced and the policy <c>yaf_tenant</c>. The migrator runs it after granting; it creates and changes
/// nothing.
/// </summary>
/// <remarks>
/// A tenant-owned table is the table of an entity type with the property <c>TenantId</c>: a tenant-owned data class, or a child whose shadow
/// property the model adds. A table without a schema of its own is in the connection's current schema. A message names a table as
/// <c>schema.table</c>, with the schema the database resolved.
/// </remarks>
internal static partial class IsolationCheck
{
    private const string Role =
        """
        SELECT r.rolsuper, r.rolbypassrls,
            coalesce((SELECT string_agg(c.oid::regclass::text, ', ' ORDER BY c.oid::regclass::text)
                FROM pg_class c WHERE c.relowner = r.oid AND c.relkind IN ('r', 'p')), '')
        FROM pg_roles r WHERE r.rolname = $1
        """;

    private const string Table =
        """
        SELECT s.name, c.relrowsecurity, c.relforcerowsecurity,
            EXISTS (SELECT 1 FROM pg_policy p WHERE p.polrelid = c.oid AND p.polname = 'yaf_tenant')
        FROM (SELECT coalesce(nullif($1, ''), current_schema(), '') AS name) s
            LEFT JOIN pg_namespace n ON n.nspname = s.name
            LEFT JOIN pg_class c ON c.relnamespace = n.oid AND c.relname = $2 AND c.relkind IN ('r', 'p')
        """;

    /// <param name="connection">An open connection to the database.</param>
    /// <param name="model">The model whose tenant-owned tables are checked.</param>
    /// <param name="runtimeRole">The role the service runs as.</param>
    /// <param name="disableRowLevelSecurity">The switch <c>Persistence:DisableRowLevelSecurity</c> (plan 0020, Q5): when
    /// <see langword="true"/>, a table that exists without row-level security enabled, forced or its policy is logged as a warning naming
    /// it instead of failing the check. The role's checks and a missing table still fail.</param>
    /// <param name="logger">Where that warning goes.</param>
    /// <param name="ct">Cancels the check.</param>
    /// <exception cref="InvalidOperationException">The role or a table fails the check; the message names it.</exception>
    public static async Task CheckAsync(
        NpgsqlConnection connection, IModel model, string runtimeRole, bool disableRowLevelSecurity, ILogger logger, CancellationToken ct)
    {
        var role = new NpgsqlCommand(Role, connection) { Parameters = { new() { Value = runtimeRole } } };
        await using (role.ConfigureAwait(false))
        {
            var reader = await role.ExecuteReaderAsync(ct).ConfigureAwait(false);
            await using (reader.ConfigureAwait(false))
            {
                var problem = !await reader.ReadAsync(ct).ConfigureAwait(false) ? "does not exist"
                    : reader.GetBoolean(0) ? "is a superuser"
                    : reader.GetBoolean(1) ? "has BYPASSRLS"
                    : reader.GetString(2) is { Length: > 0 } owned ? $"owns tables ({owned})"
                    : null;
                if (problem is not null)
                {
                    throw new InvalidOperationException(
                        $"The runtime role '{runtimeRole}' {problem}: row-level security would not bind it, so tenants are not isolated.");
                }
            }
        }

        foreach (var (schema, table) in model.GetEntityTypes()
            .Where(type => type.GetTableName() is not null && type.FindProperty(nameof(ITenantOwnedMemento.TenantId)) is not null)
            .Select(type => (Schema: type.GetSchema() ?? string.Empty, Table: type.GetTableName()!))
            .Distinct())
        {
            var command = new NpgsqlCommand(Table, connection) { Parameters = { new() { Value = schema }, new() { Value = table } } };
            await using (command.ConfigureAwait(false))
            {
                var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
                await using (reader.ConfigureAwait(false))
                {
                    await reader.ReadAsync(ct).ConfigureAwait(false);
                    var missing = await reader.IsDBNullAsync(1, ct).ConfigureAwait(false);
                    var problem = missing ? "does not exist"
                        : !reader.GetBoolean(1) ? "does not have row-level security enabled"
                        : !reader.GetBoolean(2) ? "does not have row-level security forced"
                        : !reader.GetBoolean(3) ? "has no policy yaf_tenant"
                        : null;
                    if (problem is not null && !missing && disableRowLevelSecurity)
                    {
                        Log.RowLevelSecurityNotEnforced(logger, $"{reader.GetString(0)}.{table}", problem);
                    }
                    else if (problem is not null)
                    {
                        throw new InvalidOperationException(
                            $"The tenant-owned table '{reader.GetString(0)}.{table}' {problem}: "
                            + "call EnableYafRowLevelSecurity in the migration that creates it.");
                    }
                }
            }
        }
    }

    // Event id from TelemetryCatalog. The table is a name of the schema, never data.
    private static partial class Log
    {
        [LoggerMessage(EventId = TelemetryCatalog.RowLevelSecurityNotEnforced, EventName = nameof(TelemetryCatalog.RowLevelSecurityNotEnforced),
            Level = LogLevel.Warning,
            Message = "The tenant-owned table {Table} {Problem}, and Persistence:DisableRowLevelSecurity is on: row-level security does not isolate its tenants")]
        public static partial void RowLevelSecurityNotEnforced(ILogger logger, string table, string problem);
    }
}
