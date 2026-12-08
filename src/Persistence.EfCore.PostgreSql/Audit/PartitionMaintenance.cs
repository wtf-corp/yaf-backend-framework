using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Application.Security;
using YAF.Core.Ids;
using YAF.Persistence.EfCore.Audit;

namespace YAF.Persistence.EfCore.PostgreSql.Audit;

/// <summary>
/// The <see cref="IPartitionMaintenance"/> of a context (<c>05</c> §7; plan 0023, T49, Q3, Q6). An entry point of one bounded operation: it
/// opens a scope of its own, begins the system principal's context there through <see cref="IExecutionContextScopeFactory"/> and one
/// standing cross-tenant elevation (reason <c>partition-maintenance</c>, <c>09</c> §1 S7), writes the month's checkpoints with
/// <see cref="IAuditCheckpoints"/> on the runtime connection, calls <c>yaf_drop_month</c> on the maintenance connection, records
/// <c>audit.partition_dropped</c>, and ends the elevation and the context before it returns. Its caller's scope gets no context, no
/// elevation and no data. Creating months ahead (T78) needs none of that: it only calls <c>yaf_create_month</c> on the maintenance
/// connection.
/// </summary>
/// <remarks>
/// A singleton that takes no scoped service. The maintenance connection string is checked at the first call, before any scope is opened,
/// so a host without it fails there naming the key. The maintenance role only executes the function; it reads and writes no table.
/// </remarks>
internal sealed class PartitionMaintenance<TContext>(
    IServiceScopeFactory scopes,
    string? maintenanceConnectionString,
    string maintenanceKey,
    bool development,
    ILogger<PartitionMaintenance<TContext>> logger) : IPartitionMaintenance
    where TContext : YafDbContext
{
    private const string Origin = "partition-maintenance";

    public async Task DropExpiredAsync(DateOnly month, CancellationToken ct)
    {
        if (month.Day != 1)
        {
            throw new ArgumentException("A month is given as its first day.", nameof(month));
        }

        var connectionString = MaintenanceConnectionString();
        var scope = scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var services = scope.ServiceProvider;
            var seed = new ExecutionContextSeed(null, Principal.System(Origin), null, CorrelationId.New(), Origin);
            using (services.GetRequiredService<IExecutionContextScopeFactory>().Begin(seed))
            {
                var elevation = await services.GetRequiredService<ITenantElevation>().CrossTenantAsync(Origin, ct).ConfigureAwait(false);
                await using (elevation.ConfigureAwait(false))
                {
                    await services.GetRequiredService<IAuditCheckpoints>().WriteAsync(month, ct).ConfigureAwait(false);
                    var table = services.GetRequiredService<TContext>().Model.FindEntityType(typeof(AuditRow))!.GetSchemaQualifiedTableName()!;
                    var dropped = await PartitionFunctions.DropMonthAsync(connectionString, table, month, logger, ct).ConfigureAwait(false);
                    services.GetRequiredService<ISecurityEventRecorder>().Record(new SecurityEvent
                    {
                        Type = SecurityEventTypes.AuditPartitionDropped,
                        Severity = SecurityEventSeverity.Information,
                        Outcome = SecurityEventOutcome.Success,
                        Resource = dropped,
                    });
                }
            }
        }
    }

    public Task EnsureAheadAsync(int months, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(months);
        return PartitionFunctions.CreateMonthsAheadAsync(MaintenanceConnectionString(), months, logger, ct);
    }

    // The maintenance connection string, as checked as the migrator's is: present, and with SSL Mode=VerifyFull outside Development.
    private string MaintenanceConnectionString()
    {
        if (maintenanceConnectionString is not { Length: > 0 })
        {
            throw new InvalidOperationException(
                $"{maintenanceKey} is missing: partition maintenance connects as the maintenance role.");
        }

        var builder = new NpgsqlConnectionStringBuilder(maintenanceConnectionString) { IncludeErrorDetail = development };
        if (!development && builder.SslMode != SslMode.VerifyFull)
        {
            throw new InvalidOperationException($"{maintenanceKey} must set SSL Mode=VerifyFull outside Development.");
        }

        return builder.ConnectionString;
    }
}
