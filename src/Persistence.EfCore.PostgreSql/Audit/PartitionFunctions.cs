using Microsoft.Extensions.Logging;
using Npgsql;
using YAF.Application.Telemetry;

namespace YAF.Persistence.EfCore.PostgreSql.Audit;

/// <summary>
/// The partition functions of the append-only tables (05 §7, retention by partition; §9; plan 0023, T37, Q6): <c>yaf_create_month</c> and
/// <c>yaf_drop_month</c>, both <c>SECURITY DEFINER</c>, owned by the migrator role that installs them, with <c>search_path</c> fixed and
/// <c>EXECUTE</c> revoked from <c>PUBLIC</c>, so that a role which owns no table can be let create and drop months and nothing else. The
/// migrator installs them after migrating and creates the current and the next month of each table partitioned by month.
/// </summary>
/// <remarks>
/// A table partitioned by month is a partitioned table, not itself a partition, partitioned by range of one <c>timestamp with time zone</c>
/// column, as <see cref="MonthlyPartitionMigrationExtensions.PartitionYafTableByMonth"/> makes it; the tables are read from
/// <c>pg_partitioned_table</c>. A month is named <c>&lt;table&gt;_yYYYYmMM</c> and holds the rows from its first day, 00:00 UTC, to the
/// next month's. Each month created is logged with event <see cref="TelemetryCatalog.PartitionCreated"/>, naming the month and its table.
/// </remarks>
internal static partial class PartitionFunctions
{
    // Creates the month of target_month of a table partitioned by month and returns its name, or NULL when it exists. Refuses any other
    // table, and a relation of the month's name that is not that month. Revokes every privilege on the new month from every role but its
    // owner, PUBLIC included: the default privileges give the runtime role DML on it, and a month has no row-level security policy of its
    // own (plan 0023, T40). Names reach format() only through %I and %L.
    private const string Install =
        """
        CREATE OR REPLACE FUNCTION yaf_create_month(target_table regclass, target_month date) RETURNS text
        LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $function$
        DECLARE
            schema_name text;
            table_name text;
            first_day date := make_date(extract(year FROM target_month)::int, extract(month FROM target_month)::int, 1);
            month_name text;
            existing regclass;
            grantee oid;
        BEGIN
            SELECT n.nspname, c.relname INTO schema_name, table_name
                FROM pg_class c
                    JOIN pg_namespace n ON n.oid = c.relnamespace
                    JOIN pg_partitioned_table p ON p.partrelid = c.oid
                    JOIN pg_attribute a ON a.attrelid = c.oid AND a.attnum = p.partattrs[0]
                WHERE c.oid = target_table AND NOT c.relispartition AND p.partstrat = 'r' AND p.partnatts = 1
                    AND a.atttypid = 'timestamp with time zone'::regtype;
            IF NOT FOUND THEN
                RAISE EXCEPTION 'yaf: % is not a table partitioned by month', target_table USING ERRCODE = 'invalid_parameter_value';
            END IF;
            month_name := table_name || to_char(first_day, '"_y"YYYY"m"MM');
            existing := to_regclass(format('%I.%I', schema_name, month_name));
            IF existing IS NOT NULL THEN
                IF NOT EXISTS (SELECT FROM pg_inherits WHERE inhrelid = existing AND inhparent = target_table) THEN
                    RAISE EXCEPTION 'yaf: % exists and is not a month of %', existing, target_table USING ERRCODE = 'duplicate_table';
                END IF;
                RETURN NULL;
            END IF;
            EXECUTE format('CREATE TABLE %I.%I PARTITION OF %I.%I FOR VALUES FROM (%L) TO (%L)',
                schema_name, month_name, schema_name, table_name,
                first_day::timestamp AT TIME ZONE 'UTC', (first_day + interval '1 month')::timestamp AT TIME ZONE 'UTC');
            FOR grantee IN
                SELECT DISTINCT a.grantee FROM pg_class c, aclexplode(c.relacl) a
                WHERE c.oid = format('%I.%I', schema_name, month_name)::regclass AND a.grantee <> c.relowner
            LOOP
                IF grantee = 0 THEN
                    EXECUTE format('REVOKE ALL ON TABLE %I.%I FROM PUBLIC', schema_name, month_name);
                ELSE
                    EXECUTE format('REVOKE ALL ON TABLE %I.%I FROM %I', schema_name, month_name, pg_get_userbyid(grantee));
                END IF;
            END LOOP;
            RETURN month_name;
        END
        $function$;
        REVOKE ALL ON FUNCTION yaf_create_month(regclass, date) FROM PUBLIC;

        CREATE OR REPLACE FUNCTION yaf_drop_month(target_table regclass, target_month date) RETURNS void
        LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $function$
        BEGIN
            RAISE EXCEPTION 'yaf: the month % of % is not dropped: dropping a month waits for the check of its checkpoints',
                target_month, target_table USING ERRCODE = 'feature_not_supported';
        END
        $function$;
        REVOKE ALL ON FUNCTION yaf_drop_month(regclass, date) FROM PUBLIC;
        """;

    private const string Tables =
        """
        SELECT c.oid
        FROM pg_partitioned_table p
            JOIN pg_class c ON c.oid = p.partrelid
            JOIN pg_attribute a ON a.attrelid = c.oid AND a.attnum = p.partattrs[0]
        WHERE NOT c.relispartition AND p.partstrat = 'r' AND p.partnatts = 1 AND a.atttypid = 'timestamp with time zone'::regtype
        ORDER BY c.oid
        """;

    private const string CreateMonth = "SELECT yaf_create_month($1::oid::regclass, $2), $1::oid::regclass::text";

    /// <summary>
    /// Installs or replaces the two functions and creates the month of <paramref name="now"/> and the next of each table partitioned by
    /// month, in one transaction, so that no function is ever executable by <c>PUBLIC</c>; then logs each month it created.
    /// </summary>
    /// <param name="connection">An open connection as the migrator role, which owns the tables.</param>
    /// <param name="now">The current instant; its month is taken in UTC.</param>
    /// <param name="logger">Where each created month is logged.</param>
    /// <param name="ct">Cancels the work; nothing is kept then.</param>
    public static async Task InstallAndCreateMonthsAsync(NpgsqlConnection connection, DateTimeOffset now, ILogger logger, CancellationToken ct)
    {
        var thisMonth = new DateOnly(now.UtcDateTime.Year, now.UtcDateTime.Month, 1);
        DateOnly[] months = [thisMonth, thisMonth.AddMonths(1)];
        var created = new List<(string Month, string Table)>();
        var transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        await using (transaction.ConfigureAwait(false))
        {
            var install = new NpgsqlCommand(Install, connection, transaction);
            await using (install.ConfigureAwait(false))
            {
                await install.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            foreach (var table in await TablesAsync(connection, transaction, ct).ConfigureAwait(false))
            {
                foreach (var month in months)
                {
                    if (await CreateMonthAsync(connection, transaction, table, month, ct).ConfigureAwait(false) is { } done)
                    {
                        created.Add(done);
                    }
                }
            }

            await transaction.CommitAsync(ct).ConfigureAwait(false);
        }

        foreach (var (month, table) in created)
        {
            Log.PartitionCreated(logger, month, table);
        }
    }

    private static async Task<List<uint>> TablesAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, CancellationToken ct)
    {
        var command = new NpgsqlCommand(Tables, connection, transaction);
        await using (command.ConfigureAwait(false))
        {
            var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            await using (reader.ConfigureAwait(false))
            {
                var tables = new List<uint>();
                while (await reader.ReadAsync(ct).ConfigureAwait(false))
                {
                    tables.Add(await reader.GetFieldValueAsync<uint>(0, ct).ConfigureAwait(false));
                }

                return tables;
            }
        }
    }

    // The created month's name and its table's, or null when the month existed.
    private static async Task<(string Month, string Table)?> CreateMonthAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, uint table, DateOnly month, CancellationToken ct)
    {
        var command = new NpgsqlCommand(CreateMonth, connection, transaction)
        {
            Parameters = { new() { Value = table, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Oid }, new() { Value = month } },
        };
        await using (command.ConfigureAwait(false))
        {
            var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            await using (reader.ConfigureAwait(false))
            {
                await reader.ReadAsync(ct).ConfigureAwait(false);
                return await reader.IsDBNullAsync(0, ct).ConfigureAwait(false) ? null : (reader.GetString(0), reader.GetString(1));
            }
        }
    }

    // Event id from TelemetryCatalog. The month and the table are names of the schema, never data.
    private static partial class Log
    {
        [LoggerMessage(EventId = TelemetryCatalog.PartitionCreated, EventName = nameof(TelemetryCatalog.PartitionCreated),
            Level = LogLevel.Information, Message = "Created the partition {Partition} of {Table}")]
        public static partial void PartitionCreated(ILogger logger, string partition, string table);
    }
}
