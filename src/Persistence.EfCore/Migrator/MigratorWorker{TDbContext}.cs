using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using YAF.Application.Telemetry;

namespace YAF.Persistence.EfCore.Migrator;

/// <summary>
/// The worker of a service's migrator: runs <see cref="IDatabaseMigrator{TContext}"/> once, logs the outcome and stops the host (05 §9).
/// The process exits with code 0 when the database was migrated, and with 1 when the migrator failed.
/// </summary>
/// <typeparam name="TDbContext">The context whose database is migrated.</typeparam>
/// <remarks>
/// Register it with <c>AddHostedService&lt;MigratorWorker&lt;TDbContext&gt;&gt;()</c> in a worker host that also registers the provider's
/// migrator. A cancelled run, when the host stops first, leaves the exit code alone and logs no failure.
/// </remarks>
/// <param name="migrator">The migrator of <typeparamref name="TDbContext"/>.</param>
/// <param name="lifetime">The host, which the worker stops when the migrator has run.</param>
/// <param name="logger">The logger of the outcome.</param>
public sealed partial class MigratorWorker<TDbContext>(
    IDatabaseMigrator<TDbContext> migrator,
    IHostApplicationLifetime lifetime,
    ILogger<MigratorWorker<TDbContext>> logger) : BackgroundService
    where TDbContext : YafDbContext
{
    /// <inheritdoc/>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await migrator.MigrateAsync(stoppingToken).ConfigureAwait(false);
            Log.Migrated(logger, typeof(TDbContext).Name);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            Log.Cancelled(logger, typeof(TDbContext).Name);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // The failure ends the process with a non-zero code, which the platform reads (05 §9); it is logged once, here.
            Environment.ExitCode = 1;
            Log.Failed(logger, typeof(TDbContext).Name, exception);
        }
        finally
        {
            lifetime.StopApplication();
        }
    }

    private static partial class Log
    {
        [LoggerMessage(EventId = TelemetryCatalog.Migrated, EventName = nameof(TelemetryCatalog.Migrated), Level = LogLevel.Information, Message = "Migrated the database of {ContextName}")]
        public static partial void Migrated(ILogger logger, string contextName);

        [LoggerMessage(EventId = TelemetryCatalog.MigrationFailed, EventName = nameof(TelemetryCatalog.MigrationFailed), Level = LogLevel.Critical, Message = "Migrating the database of {ContextName} failed")]
        public static partial void Failed(ILogger logger, string contextName, Exception exception);

        [LoggerMessage(EventId = TelemetryCatalog.MigrationCancelled, EventName = nameof(TelemetryCatalog.MigrationCancelled), Level = LogLevel.Warning, Message = "Migrating the database of {ContextName} was cancelled")]
        public static partial void Cancelled(ILogger logger, string contextName);
    }
}
