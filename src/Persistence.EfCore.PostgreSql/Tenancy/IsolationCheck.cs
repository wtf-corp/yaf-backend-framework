using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Npgsql;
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
/// property the model adds. A table without a schema of its own is in the connection's current schema.
/// </remarks>
internal static class IsolationCheck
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
        SELECT c.relrowsecurity, c.relforcerowsecurity,
            EXISTS (SELECT 1 FROM pg_policy p WHERE p.polrelid = c.oid AND p.polname = 'yaf_tenant')
        FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
        WHERE n.nspname = coalesce(nullif($1, ''), current_schema()) AND c.relname = $2 AND c.relkind IN ('r', 'p')
        """;

    /// <exception cref="InvalidOperationException">The role or a table fails the check; the message names it.</exception>
    public static async Task CheckAsync(NpgsqlConnection connection, IModel model, string runtimeRole, CancellationToken ct)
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
                    var problem = !await reader.ReadAsync(ct).ConfigureAwait(false) ? "does not exist"
                        : !reader.GetBoolean(0) ? "does not have row-level security enabled"
                        : !reader.GetBoolean(1) ? "does not have row-level security forced"
                        : !reader.GetBoolean(2) ? "has no policy yaf_tenant"
                        : null;
                    if (problem is not null)
                    {
                        throw new InvalidOperationException(
                            $"The tenant-owned table '{table}' {problem}: call EnableYafRowLevelSecurity in the migration that creates it.");
                    }
                }
            }
        }
    }
}
