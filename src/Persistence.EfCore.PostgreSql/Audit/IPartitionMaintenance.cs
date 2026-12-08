namespace YAF.Persistence.EfCore.PostgreSql.Audit;

/// <summary>
/// Creates months ahead of the tables partitioned by month and drops expired months of the audit trail (<c>05</c> §7, Retention by
/// partition): a month of <c>yaf_audit</c>, with the same month of <c>yaf_audit_seals</c>, is dropped only after each tenant with rows in
/// it has a signed checkpoint, which verification then starts from.
/// Until the retention job of a later release calls it, the app or its operator does.
/// </summary>
/// <remarks>
/// Registered by <see cref="YafPostgresServiceCollectionExtensions.AddYafPostgres{TContext}"/> for a context that implements
/// <see cref="YAF.Persistence.EfCore.Audit.IAuditDbContext"/>. The host must also run <c>AddYafApplication</c>.
/// </remarks>
public interface IPartitionMaintenance
{
    /// <summary>
    /// Writes the checkpoints of <paramref name="month"/> and then drops that month of <c>yaf_audit</c> and <c>yaf_audit_seals</c>. The
    /// checkpoints are written on the service's connection <c>ConnectionStrings:&lt;name&gt;</c>, in a scope of their own as the system
    /// principal, in one cross-tenant elevation with reason <c>partition-maintenance</c> that is recorded as <c>elevation.started</c> and
    /// <c>elevation.ended</c> and ends before the method returns. The drop is the database function <c>yaf_drop_month</c>, called on
    /// <c>ConnectionStrings:&lt;name&gt;-maintenance</c> as the maintenance role, which refuses a month that is not past or whose
    /// checkpoints are missing. A dropped month is recorded as the security event <c>audit.partition_dropped</c> and logged.
    /// </summary>
    /// <param name="month">The month, as its first day. Until retention periods exist every month before the current one, in UTC by the
    /// database's clock, is expired.</param>
    /// <param name="ct">Cancels the work; checkpoints already written stay written and the month stays.</param>
    /// <returns>A task that completes when the month is dropped.</returns>
    /// <exception cref="ArgumentException"><paramref name="month"/> is not the first day of a month.</exception>
    /// <exception cref="InvalidOperationException">The connection string <c>ConnectionStrings:&lt;name&gt;-maintenance</c> is missing, or
    /// outside Development does not set <c>SSL Mode=VerifyFull</c>, named in the message; or a row of the month cannot be sealed yet, so it
    /// gets no checkpoint.</exception>
    /// <exception cref="Npgsql.PostgresException">The database refused the drop: <c>22023</c> for a month that is not past,
    /// <c>55000</c> for a month whose checkpoints are missing or do not cover its rows, <c>42P01</c> for a month that does not exist.</exception>
    /// <example>
    /// <code language="csharp">
    /// await services.GetRequiredService&lt;IPartitionMaintenance&gt;().DropExpiredAsync(new DateOnly(2026, 1, 1), ct);
    /// </code>
    /// </example>
    Task DropExpiredAsync(DateOnly month, CancellationToken ct);

    /// <summary>
    /// Ensures that the current month and the next <paramref name="months"/> months of each table partitioned by month exist, so that no row
    /// arrives before its month does. The months are created by the database function <c>yaf_create_month</c>, called on
    /// <c>ConnectionStrings:&lt;name&gt;-maintenance</c> as the maintenance role, in one transaction; a month that exists is left as it is.
    /// Each month created is logged. Creating a month needs no execution context and no elevation, and the method begins neither; it reads
    /// and writes no table as the runtime role.
    /// </summary>
    /// <param name="months">How many months after the current one, in UTC by the database's clock, to create; <c>0</c> ensures the current
    /// month only.</param>
    /// <param name="ct">Cancels the work; no month is created then.</param>
    /// <returns>A task that completes when the months exist.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="months"/> is negative.</exception>
    /// <exception cref="InvalidOperationException">The connection string <c>ConnectionStrings:&lt;name&gt;-maintenance</c> is missing, or
    /// outside Development does not set <c>SSL Mode=VerifyFull</c>, named in the message.</exception>
    /// <exception cref="Npgsql.PostgresException">The database refused to create a month: <c>42P07</c> for a table of the month's name that
    /// is not that month, <c>42501</c> when the maintenance role may not execute the function.</exception>
    /// <example>
    /// <code language="csharp">
    /// await services.GetRequiredService&lt;IPartitionMaintenance&gt;().EnsureAheadAsync(3, ct);
    /// </code>
    /// </example>
    Task EnsureAheadAsync(int months, CancellationToken ct);
}
