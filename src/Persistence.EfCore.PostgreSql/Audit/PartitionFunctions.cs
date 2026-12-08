using System.Globalization;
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
/// A table partitioned by month is one of YAF's append-only tables, <c>yaf_audit</c>, <c>yaf_audit_seals</c>, <c>yaf_business_events</c>
/// and <c>yaf_security_events</c>, as a partitioned table, not itself a partition, partitioned by range of one
/// <c>timestamp with time zone</c> column, as <see cref="MonthlyPartitionMigrationExtensions.PartitionYafTableByMonth"/> makes it; the
/// tables are read from <c>pg_partitioned_table</c>. An app's table partitioned the same way is not one (plan 0024, T13): the migrator
/// creates no month of it, and <c>yaf_create_month</c> refuses it. A month is named <c>&lt;table&gt;_yYYYYmMM</c> and holds the rows from its first day, 00:00 UTC, to the
/// next month's. Each month created is logged with event <see cref="TelemetryCatalog.PartitionCreated"/>, naming the month and its table, and
/// each month dropped with event <see cref="TelemetryCatalog.PartitionDropped"/>.
/// </remarks>
internal static partial class PartitionFunctions
{
    // Drops the month of target_month of yaf_audit and the same month of yaf_audit_seals, in the caller's transaction (plan 0023, T49). The
    // tables are under forced row-level security, which binds their owner too, so the function turns yaf.bypass_rls on for its checks and
    // restores the caller's value before it returns; a refusal aborts the caller's transaction, which restores it too. A function declared
    // with SET yaf.bypass_rls would need a superuser's GRANT SET ON PARAMETER for the migrator, since PostgreSQL 15. It refuses any other table (the event tables wait for retention
    // periods), a month that is not before the current one in UTC by the database's clock, and a month with a row that is not sealed or a
    // tenant whose last sequence there has no checkpoint at or beyond it. The months are locked before the check, so no row arrives after it.
    // It locks the parents first, yaf_audit and then yaf_audit_seals, ACCESS EXCLUSIVE, which dropping a month takes on its parent anyway
    // (plan 0024, T1, research §1): a reader locks a parent before its months, so a function that held a month and then asked for the parent
    // deadlocked with a reader holding the parent. Every transaction that reads both tables must name yaf_audit before yaf_audit_seals, as
    // YAF's sealer and verifier do; one that holds the seals and then asks for yaf_audit can still deadlock with the function.
    //
    // Creates the month of target_month of a table partitioned by month and returns its name, or NULL when it exists. Refuses any other
    // table, an app's table partitioned by range of a timestamp with time zone column too (plan 0024, T13), and a relation of the month's name that is not that month. Revokes every privilege on the new month from every role but its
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
                    AND c.relname IN ('yaf_audit', 'yaf_audit_seals', 'yaf_business_events', 'yaf_security_events')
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
        DECLARE
            schema_name text;
            first_day date := make_date(extract(year FROM target_month)::int, extract(month FROM target_month)::int, 1);
            suffix text := to_char(first_day, '"_y"YYYY"m"MM');
            audit_month regclass;
            seals_month regclass;
            unchecked boolean;
            bypass text := current_setting('yaf.bypass_rls', true);
        BEGIN
            SELECT n.nspname INTO schema_name FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
                WHERE c.oid = target_table AND c.relname = 'yaf_audit' AND c.relkind = 'p';
            IF NOT FOUND THEN
                RAISE EXCEPTION 'yaf: % is not dropped by month; only yaf_audit is, until retention periods exist', target_table
                    USING ERRCODE = 'invalid_parameter_value';
            END IF;
            IF first_day >= date_trunc('month', now() AT TIME ZONE 'UTC')::date THEN
                RAISE EXCEPTION 'yaf: the month % of % is not past', first_day, target_table USING ERRCODE = 'invalid_parameter_value';
            END IF;
            audit_month := to_regclass(format('%I.%I', schema_name, 'yaf_audit' || suffix));
            IF audit_month IS NULL OR NOT EXISTS (SELECT FROM pg_inherits WHERE inhrelid = audit_month AND inhparent = target_table) THEN
                RAISE EXCEPTION 'yaf: % has no month %', target_table, first_day USING ERRCODE = 'undefined_table';
            END IF;
            seals_month := to_regclass(format('%I.%I', schema_name, 'yaf_audit_seals' || suffix));
            IF seals_month IS NOT NULL AND NOT EXISTS (SELECT FROM pg_inherits
                    WHERE inhrelid = seals_month AND inhparent = format('%I.yaf_audit_seals', schema_name)::regclass) THEN
                RAISE EXCEPTION 'yaf: % exists and is not a month of yaf_audit_seals', seals_month USING ERRCODE = 'duplicate_table';
            END IF;
            PERFORM set_config('yaf.bypass_rls', 'on', true);
            EXECUTE format('LOCK TABLE ONLY %I.yaf_audit IN ACCESS EXCLUSIVE MODE', schema_name);
            EXECUTE format('LOCK TABLE ONLY %I.yaf_audit_seals IN ACCESS EXCLUSIVE MODE', schema_name);
            EXECUTE format('LOCK TABLE %s IN ACCESS EXCLUSIVE MODE', audit_month);
            IF seals_month IS NOT NULL THEN
                EXECUTE format('LOCK TABLE %s IN ACCESS EXCLUSIVE MODE', seals_month);
            END IF;
            EXECUTE format($check$
                SELECT EXISTS (
                    SELECT FROM %1$I.yaf_audit a
                    WHERE a.occurred_at >= $1 AND a.occurred_at < $2 AND NOT EXISTS (
                        SELECT FROM %1$I.yaf_audit_seals s WHERE s.audit_id = a.id AND s.occurred_at = a.occurred_at))
                OR EXISTS (
                    SELECT FROM (
                        SELECT s.tenant_id, max(s.sequence) AS last_sequence FROM %1$I.yaf_audit_seals s
                        WHERE s.occurred_at >= $1 AND s.occurred_at < $2 GROUP BY s.tenant_id) t
                    WHERE NOT EXISTS (
                        SELECT FROM %1$I.yaf_audit_checkpoints k
                        WHERE k.tenant_id = t.tenant_id AND k.month = $3 AND k.last_sequence >= t.last_sequence))
                $check$, schema_name)
                INTO unchecked
                USING first_day::timestamp AT TIME ZONE 'UTC', (first_day + interval '1 month')::timestamp AT TIME ZONE 'UTC', first_day;
            IF unchecked THEN
                RAISE EXCEPTION 'yaf: the month % of % is not dropped: a row of it is not covered by a checkpoint', first_day, target_table
                    USING ERRCODE = 'object_not_in_prerequisite_state';
            END IF;
            IF seals_month IS NOT NULL THEN
                EXECUTE format('DROP TABLE %s', seals_month);
            END IF;
            EXECUTE format('DROP TABLE %s', audit_month);
            PERFORM set_config('yaf.bypass_rls', coalesce(bypass, ''), true);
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
            AND c.relname IN ('yaf_audit', 'yaf_audit_seals', 'yaf_business_events', 'yaf_security_events')
        ORDER BY c.oid
        """;

    private const string CreateMonth = "SELECT yaf_create_month($1::oid::regclass, $2), $1::oid::regclass::text";

    private const string ThisMonth = "SELECT date_trunc('month', now() AT TIME ZONE 'UTC')::date";

    private const string DropMonth = "SELECT yaf_drop_month($1::text::regclass, $2)";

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

            await CreateMonthsAsync(connection, transaction, months, created, ct).ConfigureAwait(false);
            await transaction.CommitAsync(ct).ConfigureAwait(false);
        }

        LogCreated(logger, created);
    }

    /// <summary>
    /// Creates the month of the database's clock, in UTC, and the next <paramref name="months"/> months of each table partitioned by month
    /// through <c>yaf_create_month</c>, in one transaction on a connection of its own; then logs each month it created (plan 0023, T78).
    /// </summary>
    /// <param name="connectionString">The maintenance role's connection string, whose role may execute the functions and nothing else.</param>
    /// <param name="months">How many months after the current one to create; not negative.</param>
    /// <param name="logger">Where each created month is logged.</param>
    /// <param name="ct">Cancels the work; nothing is kept then.</param>
    public static async Task CreateMonthsAheadAsync(string connectionString, int months, ILogger logger, CancellationToken ct)
    {
        var created = new List<(string Month, string Table)>();
        var connection = new NpgsqlConnection(connectionString);
        await using (connection.ConfigureAwait(false))
        {
            await connection.OpenAsync(ct).ConfigureAwait(false);
            var transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
            await using (transaction.ConfigureAwait(false))
            {
                var command = new NpgsqlCommand(ThisMonth, connection, transaction);
                DateOnly thisMonth;
                await using (command.ConfigureAwait(false))
                {
                    thisMonth = (DateOnly)(await command.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
                }

                var ahead = Enumerable.Range(0, months + 1).Select(thisMonth.AddMonths).ToList();
                await CreateMonthsAsync(connection, transaction, ahead, created, ct).ConfigureAwait(false);
                await transaction.CommitAsync(ct).ConfigureAwait(false);
            }
        }

        LogCreated(logger, created);
    }

    /// <summary>
    /// Drops the month of <paramref name="month"/> of the audit trail through <c>yaf_drop_month</c> on a connection of its own, then logs it
    /// with event <see cref="TelemetryCatalog.PartitionDropped"/>.
    /// </summary>
    /// <param name="connectionString">The maintenance role's connection string, whose role may execute the function and nothing else.</param>
    /// <param name="table">The audit table's name, qualified by its schema when it has one.</param>
    /// <param name="month">The month, as its first day.</param>
    /// <param name="logger">Where the dropped month is logged.</param>
    /// <param name="ct">Cancels the work; the month stays then.</param>
    /// <returns>The name of the dropped month of <paramref name="table"/>.</returns>
    public static async Task<string> DropMonthAsync(string connectionString, string table, DateOnly month, ILogger logger, CancellationToken ct)
    {
        var connection = new NpgsqlConnection(connectionString);
        await using (connection.ConfigureAwait(false))
        {
            await connection.OpenAsync(ct).ConfigureAwait(false);
            var command = new NpgsqlCommand(DropMonth, connection) { Parameters = { new() { Value = table }, new() { Value = month } } };
            await using (command.ConfigureAwait(false))
            {
                await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }
        }

        var dropped = string.Create(CultureInfo.InvariantCulture, $"{table}_y{month:yyyy}m{month:MM}");
        Log.PartitionDropped(logger, dropped, table);
        return dropped;
    }

    // Creates each of the months of each table partitioned by month and adds the months created to created.
    private static async Task CreateMonthsAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, IReadOnlyList<DateOnly> months, List<(string Month, string Table)> created,
        CancellationToken ct)
    {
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
    }

    private static void LogCreated(ILogger logger, List<(string Month, string Table)> created)
    {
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

        [LoggerMessage(EventId = TelemetryCatalog.PartitionDropped, EventName = nameof(TelemetryCatalog.PartitionDropped),
            Level = LogLevel.Information, Message = "Dropped the partition {Partition} of {Table}")]
        public static partial void PartitionDropped(ILogger logger, string partition, string table);
    }
}
