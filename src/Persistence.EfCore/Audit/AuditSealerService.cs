using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Application.Telemetry;
using YAF.Core.Ids;

namespace YAF.Persistence.EfCore.Audit;

/// <summary>
/// Runs the <see cref="IAuditSealer"/> at start and then every <see cref="AuditOptions.SealInterval"/> (<c>05</c> §7; plan 0023, Q2). A hosted
/// singleton that takes no scoped service: it opens one scope for its lifetime, as the system principal, and one standing cross-tenant
/// elevation in it (<c>elevation.started</c>, reason <c>audit-sealer</c>, once at start; <c>09</c> §1 S7), and seals in that scope, each
/// batch in a transaction of its own with a cleared change tracker.
/// </summary>
/// <remarks>
/// It does not run in a migrator, a host that runs <c>MigratorWorker&lt;TDbContext&gt;</c>, nor in a host without the execution context
/// services of <c>AddYafApplication</c>, where it logs once (event 2007) that it does not seal. A run that fails is logged with event 2007 by
/// the exception's type, never its message, and the next run starts at the next interval; the rows stay unsealed until then.
/// </remarks>
internal sealed partial class AuditSealerService(
    IServiceScopeFactory scopes,
    IServiceProviderIsService services,
    IOptions<AuditOptions> options,
    TimeProvider timeProvider,
    ILogger<AuditSealerService> logger,
    bool migrator) : BackgroundService
{
    private const string Origin = "audit-sealer";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (migrator)
        {
            return;
        }

        if (!services.IsService(typeof(IExecutionContextScopeFactory)))
        {
            Log.SealerFailed(logger, LogLevel.Warning, "the host has no execution context services; call AddYafApplication");
            return;
        }

        try
        {
            var scope = scopes.CreateAsyncScope();
            await using (scope.ConfigureAwait(false))
            {
                var seed = new ExecutionContextSeed(null, Principal.System(Origin), null, CorrelationId.New(), Origin);
                using (scope.ServiceProvider.GetRequiredService<IExecutionContextScopeFactory>().Begin(seed))
                {
                    var elevation = await scope.ServiceProvider.GetRequiredService<ITenantElevation>().CrossTenantAsync(Origin, stoppingToken)
                        .ConfigureAwait(false);
                    await using (elevation.ConfigureAwait(false))
                    {
                        await SealEveryIntervalAsync(scope.ServiceProvider.GetRequiredService<IAuditSealer>(), stoppingToken).ConfigureAwait(false);
                    }
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The host stops; the rows not yet sealed are sealed by the next start.
        }
    }

    private async Task SealEveryIntervalAsync(IAuditSealer sealer, CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(options.Value.SealInterval, timeProvider);
        do
        {
            try
            {
                await sealer.SealAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException && !stoppingToken.IsCancellationRequested)
            {
                // The message of a database error may hold a value of a row (12 §2 rule 3), so only the type is logged.
                Log.SealerFailed(logger, LogLevel.Error, $"a run failed with {exception.GetType()}");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }

    private static partial class Log
    {
        [LoggerMessage(EventId = TelemetryCatalog.SealerFailed, EventName = nameof(TelemetryCatalog.SealerFailed), Message = "The audit sealer did not seal: {Reason}")]
        public static partial void SealerFailed(ILogger logger, LogLevel level, string reason);
    }
}
