using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using YAF.Domain.Mementos;

namespace YAF.Testing.Integration.Security;

/// <summary>
/// Checks in the database that row-level security protects every tenant-owned table of a context's model (05 §4; 15 §4 rule 7): each has
/// row-level security enabled and forced and the policy <c>yaf_tenant</c>, as <c>EnableYafRowLevelSecurity</c> sets them up in a
/// migration.
/// </summary>
/// <remarks>
/// A tenant-owned table is the table of an entity type with the property <c>TenantId</c>: a tenant-owned data class, or a child whose shadow
/// property the model adds. A table marked <c>[SharedAcrossTenants]</c> has no tenant and is not checked. A table without a schema of its
/// own is looked up in the connection's current schema.
/// </remarks>
public static class RowLevelSecurityAssert
{
    private const string Table =
        """
        SELECT c.relrowsecurity, c.relforcerowsecurity,
            EXISTS (SELECT 1 FROM pg_policies p WHERE p.schemaname = n.nspname AND p.tablename = c.relname AND p.policyname = 'yaf_tenant')
        FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
        WHERE n.nspname = coalesce(nullif($1, ''), current_schema()) AND c.relname = $2 AND c.relkind IN ('r', 'p')
        """;

    /// <summary>Fails unless every tenant-owned table of <paramref name="db"/>'s model is under row-level security with the policy
    /// <c>yaf_tenant</c>.</summary>
    /// <param name="db">A context of the service on PostgreSQL whose database is migrated; any of its logins may run the check, which only
    /// reads the catalog.</param>
    /// <param name="ct">Cancels the check.</param>
    /// <returns>A task that completes when every tenant-owned table is protected.</returns>
    /// <exception cref="YafAssertionException">A tenant-owned table does not exist, does not have row-level security enabled or forced, or
    /// has no policy <c>yaf_tenant</c>; the message names every such table and what it lacks.</exception>
    /// <example>
    /// <code>
    /// [Fact]
    /// public async Task AllTenantTables_AreProtected()
    /// {
    ///     using var scope = factory.Services.CreateScope();
    ///     await RowLevelSecurityAssert.AllTenantTablesProtectedAsync(scope.ServiceProvider.GetRequiredService&lt;CatalogDbContext&gt;());
    /// }
    /// </code>
    /// </example>
    public static async Task AllTenantTablesProtectedAsync(DbContext db, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        var tables = db.Model.GetEntityTypes()
            .Where(type => type.GetTableName() is not null && type.FindProperty(nameof(ITenantOwnedMemento.TenantId)) is not null)
            .Select(type => (Schema: type.GetSchema() ?? string.Empty, Table: type.GetTableName()!))
            .Distinct();
        List<string> problems = [];
        await db.Database.OpenConnectionAsync(ct).ConfigureAwait(false);
        try
        {
            foreach (var (schema, table) in tables)
            {
                if (await ProblemAsync(db.Database.GetDbConnection(), schema, table, ct).ConfigureAwait(false) is { } problem)
                {
                    problems.Add($"The tenant-owned table '{table}' {problem}.");
                }
            }
        }
        finally
        {
            await db.Database.CloseConnectionAsync().ConfigureAwait(false);
        }

        if (problems.Count > 0)
        {
            throw new YafAssertionException(
                string.Join('\n', problems) + "\nCall EnableYafRowLevelSecurity in the migration that creates each table.");
        }
    }

    private static async Task<string?> ProblemAsync(DbConnection connection, string schema, string table, CancellationToken ct)
    {
        var command = connection.CreateCommand();
        await using (command.ConfigureAwait(false))
        {
            command.CommandText = Table;
            foreach (var value in (string[])[schema, table])
            {
                var parameter = command.CreateParameter();
                parameter.Value = value;
                command.Parameters.Add(parameter);
            }

            var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            await using (reader.ConfigureAwait(false))
            {
                return !await reader.ReadAsync(ct).ConfigureAwait(false) ? "does not exist"
                    : !reader.GetBoolean(0) ? "does not have row-level security enabled"
                    : !reader.GetBoolean(1) ? "does not have row-level security forced"
                    : !reader.GetBoolean(2) ? "has no policy yaf_tenant"
                    : null;
            }
        }
    }
}
