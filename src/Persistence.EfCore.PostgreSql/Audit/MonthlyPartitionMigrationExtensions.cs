using Microsoft.EntityFrameworkCore.Migrations;

namespace YAF.Persistence.EfCore.PostgreSql.Audit;

/// <summary>
/// Partitions an append-only table by month from a migration (05 §7, retention by partition): <c>yaf_audit</c> and <c>yaf_audit_seals</c>
/// by <c>occurred_at</c>, and the event stores the same way. Call it in the migration that creates such a table.
/// </summary>
/// <remarks>
/// PostgreSQL cannot turn a table into a partitioned one in place, and EF Core creates a plain table. The helper replaces the table that
/// <c>CreateTable</c> just made, still empty, with a table of the same name partitioned by range of the column: same columns, defaults,
/// check and not-null constraints, comments, key, unique and foreign-key constraints and indexes, under their names. PostgreSQL requires the
/// partition column in the key and in every unique index; the model of the framework's tables declares it. The model snapshot stays as EF
/// Core generates it. The helper creates no month and no default partition: a row whose month has no partition is refused, and the
/// migrator creates the current and the next month. A month created with <c>PARTITION OF</c> has no row-level security of its own, so no
/// role may be granted anything on a month; statements go through the parent.
/// </remarks>
public static class MonthlyPartitionMigrationExtensions
{
    /// <summary>
    /// Replaces <paramref name="table"/>, created earlier in the same migration and still empty, with a table partitioned by range of
    /// <paramref name="column"/>.
    /// </summary>
    /// <param name="migrationBuilder">The builder of the migration's <c>Up</c>, after <c>CreateTable</c> and before
    /// <c>EnableYafRowLevelSecurity</c>, whose policy would not be carried over.</param>
    /// <param name="table">The table's name as it is in the database, found on the search path; it is quoted as an identifier.</param>
    /// <param name="column">The partition column, a <c>timestamp with time zone</c> that is part of the table's primary key.</param>
    /// <returns>The same <paramref name="migrationBuilder"/>.</returns>
    /// <exception cref="ArgumentException"><paramref name="table"/> or <paramref name="column"/> is empty or white space.</exception>
    /// <remarks>
    /// When the migration runs, it fails, and the migration's transaction is rolled back, when the table is missing, is not a plain table,
    /// has row-level security enabled, holds rows, or is referenced by another object, such as a foreign key of another table; and when the
    /// key or a unique index does not hold the column.
    /// </remarks>
    /// <example>
    /// <code>
    /// migrationBuilder.CreateTable(name: "yaf_audit", /* … */);
    /// migrationBuilder.PartitionYafTableByMonth("yaf_audit", "occurred_at");
    /// migrationBuilder.EnableYafRowLevelSecurity("yaf_audit");
    /// </code>
    /// </example>
    public static MigrationBuilder PartitionYafTableByMonth(this MigrationBuilder migrationBuilder, string table, string column)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        ArgumentException.ThrowIfNullOrWhiteSpace(column);

        // The names reach the block only as string literals; the block quotes them with format('%I'). The statements that rebuild the key,
        // the constraints and the indexes are read from the catalog before the plain table is dropped.
        var block = $$"""
            DECLARE
                source regclass := {{Literal(Quote(table))}}::regclass;
                partition_column text := {{Literal(column)}};
                schema_name text;
                table_name text;
                qualified text;
                staging text;
                has_rows boolean;
                table_comment text;
                rebuild text[];
                statement text;
            BEGIN
                SELECT n.nspname, c.relname INTO schema_name, table_name
                    FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
                    WHERE c.oid = source AND c.relkind = 'r' AND NOT c.relrowsecurity;
                IF NOT FOUND THEN
                    RAISE EXCEPTION 'yaf: % is not a plain table without row-level security; partition it right after CreateTable', source;
                END IF;
                EXECUTE format('SELECT EXISTS (SELECT FROM %s)', source) INTO has_rows;
                IF has_rows THEN
                    RAISE EXCEPTION 'yaf: % holds rows; only an empty table is partitioned', source;
                END IF;
                qualified := format('%I.%I', schema_name, table_name);
                staging := 'yaf_partitioning_' || source::oid;
                table_comment := obj_description(source, 'pg_class');
                rebuild := ARRAY(
                    SELECT format('ALTER TABLE %s ADD CONSTRAINT %I %s', qualified, conname, pg_get_constraintdef(oid))
                        FROM pg_constraint WHERE conrelid = source AND contype IN ('p', 'u', 'x', 'f') ORDER BY contype = 'f', conname)
                    || ARRAY(
                    SELECT pg_get_indexdef(i.indexrelid) FROM pg_index i
                        WHERE i.indrelid = source
                            AND NOT EXISTS (SELECT FROM pg_constraint WHERE conrelid = source AND conindid = i.indexrelid)
                        ORDER BY i.indexrelid);
                EXECUTE format('ALTER TABLE %s RENAME TO %I', qualified, staging);
                EXECUTE format('CREATE TABLE %s (LIKE %I.%I INCLUDING ALL EXCLUDING INDEXES) PARTITION BY RANGE (%I)',
                    qualified, schema_name, staging, partition_column);
                EXECUTE format('DROP TABLE %I.%I', schema_name, staging);
                FOREACH statement IN ARRAY rebuild LOOP
                    EXECUTE statement;
                END LOOP;
                IF table_comment IS NOT NULL THEN
                    EXECUTE format('COMMENT ON TABLE %s IS %L', qualified, table_comment);
                END IF;
            END
            """;
        migrationBuilder.Sql($"DO {Literal(block)};");
        return migrationBuilder;
    }

    // A quoted identifier in PostgreSQL ends only at a lone double quote, so doubling every quote keeps the name one identifier.
    private static string Quote(string identifier) => $"\"{identifier.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";

    // A standard string literal ends only at a lone single quote, so doubling every quote keeps the text one literal.
    private static string Literal(string text) => $"'{text.Replace("'", "''", StringComparison.Ordinal)}'";
}
