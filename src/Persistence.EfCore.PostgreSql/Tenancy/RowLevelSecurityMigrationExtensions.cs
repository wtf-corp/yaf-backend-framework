using Microsoft.EntityFrameworkCore.Migrations;

namespace YAF.Persistence.EfCore.PostgreSql.Tenancy;

/// <summary>
/// Puts a tenant-owned table under PostgreSQL row-level security from a migration (05 §4 item 2): the second layer of tenant isolation,
/// beside the query filter. Call it in every migration that creates a tenant-owned table.
/// </summary>
/// <remarks>
/// The policy <c>yaf_tenant</c> lets a row through when its <c>tenant_id</c> is one of the tenants in the transaction-local setting
/// <c>yaf.tenant_ids</c>, or when <c>yaf.bypass_rls</c> is <c>on</c> inside a cross-tenant elevation. Both settings are read through
/// scalar sub-selects so the planner evaluates them once per statement. Without the settings no row is visible and no row can be
/// written. A superuser and a role with <c>BYPASSRLS</c> are not bound by the policy; the table's owner is, because the table is forced.
/// Row-level security guards against application bugs, not against arbitrary SQL run as the runtime role, which could set the settings
/// itself.
/// </remarks>
public static class RowLevelSecurityMigrationExtensions
{
    // The cast around the scalar sub-select makes PostgreSQL take the array form of ANY (plan 0018, research §5; deviation 2).
    private const string Expression =
        "(tenant_id = ANY ((SELECT string_to_array(current_setting('yaf.tenant_ids', true), ',')::uuid[])::uuid[])"
        + " OR (SELECT current_setting('yaf.bypass_rls', true)) = 'on')";

    /// <summary>
    /// Enables and forces row-level security on <paramref name="table"/> and creates the policy <c>yaf_tenant</c> on its
    /// <c>tenant_id</c> column, for both reads and writes.
    /// </summary>
    /// <param name="migrationBuilder">The builder of the migration's <c>Up</c>, after the table was created.</param>
    /// <param name="table">The table's name as it is in the database; it is quoted as an identifier.</param>
    /// <param name="schema">The table's schema, quoted as an identifier; <see langword="null"/> for the search path.</param>
    /// <returns>The same <paramref name="migrationBuilder"/>.</returns>
    /// <exception cref="ArgumentException"><paramref name="table"/>, or a schema that is given, is empty or white space.</exception>
    /// <example>
    /// <code>
    /// migrationBuilder.CreateTable(name: "sessions", /* … */);
    /// migrationBuilder.EnableYafRowLevelSecurity("sessions");
    /// </code>
    /// </example>
    public static MigrationBuilder EnableYafRowLevelSecurity(this MigrationBuilder migrationBuilder, string table, string? schema = null)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        var name = QualifiedName(table, schema);
        migrationBuilder.Sql($"ALTER TABLE {name} ENABLE ROW LEVEL SECURITY;");
        migrationBuilder.Sql($"ALTER TABLE {name} FORCE ROW LEVEL SECURITY;");
        migrationBuilder.Sql($"CREATE POLICY yaf_tenant ON {name} USING {Expression} WITH CHECK {Expression};");
        return migrationBuilder;
    }

    /// <summary>
    /// Drops the policy <c>yaf_tenant</c> from <paramref name="table"/> and switches forced and enabled row-level security off: the
    /// opposite of <see cref="EnableYafRowLevelSecurity"/>, for the migration's <c>Down</c>.
    /// </summary>
    /// <param name="migrationBuilder">The builder of the migration's <c>Down</c>.</param>
    /// <param name="table">The table's name as it is in the database; it is quoted as an identifier.</param>
    /// <param name="schema">The table's schema, quoted as an identifier; <see langword="null"/> for the search path.</param>
    /// <returns>The same <paramref name="migrationBuilder"/>.</returns>
    /// <exception cref="ArgumentException"><paramref name="table"/>, or a schema that is given, is empty or white space.</exception>
    public static MigrationBuilder DisableYafRowLevelSecurity(this MigrationBuilder migrationBuilder, string table, string? schema = null)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        var name = QualifiedName(table, schema);
        migrationBuilder.Sql($"DROP POLICY yaf_tenant ON {name};");
        migrationBuilder.Sql($"ALTER TABLE {name} NO FORCE ROW LEVEL SECURITY;");
        migrationBuilder.Sql($"ALTER TABLE {name} DISABLE ROW LEVEL SECURITY;");
        return migrationBuilder;
    }

    private static string QualifiedName(string table, string? schema)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        if (schema is null)
        {
            return Quote(table);
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(schema);
        return $"{Quote(schema)}.{Quote(table)}";
    }

    // A quoted identifier in PostgreSQL ends only at a lone double quote, so doubling every quote keeps the name one identifier.
    private static string Quote(string identifier) => $"\"{identifier.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
}
