using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Application.Security;
using YAF.Application.Telemetry;
using YAF.Core.Ids;
using YAF.Infrastructure.Health;

namespace YAF.Persistence.EfCore.Audit;

/// <summary>
/// Runs the <see cref="IAuditSealer"/> at start and then every <see cref="AuditOptions.SealInterval"/> (<c>05</c> §7; plan 0023, Q2). A hosted
/// singleton that takes no scoped service: it opens one scope for its lifetime, as the system principal, and one standing cross-tenant
/// elevation in it (<c>elevation.started</c>, reason <c>audit-sealer</c>, once at start; <c>09</c> §1 S7), and seals in that scope, each
/// batch in a transaction of its own with a cleared change tracker. After each run it measures the unsealed rows into the
/// <see cref="UnsealedAuditMonitor"/>. It beats its heartbeat <c>yaf.audit-sealer</c> (<c>07</c> §4) on each tick and after each batch, so that
/// draining a backlog longer than three intervals does not stall liveness.
/// </summary>
/// <remarks>
/// It does not run in a migrator, a host that runs <c>MigratorWorker&lt;TDbContext&gt;</c>, nor in a host without the execution context
/// services of <c>AddYafApplication</c>, where it logs once (event 2007) that it does not seal. A run that fails is logged with event 2007 by
/// the exception's type, never its message, and the next run starts at the next interval; the rows stay unsealed until then. An exception while
/// the host stops is logged the same way and does not reach the host.
/// </remarks>
internal sealed partial class AuditSealerService(
    IServiceScopeFactory scopes,
    IServiceProviderIsService services,
    IHeartbeatRegistry heartbeats,
    UnsealedAuditMonitor monitor,
    IOptions<AuditOptions> options,
    TimeProvider timeProvider,
    ILogger<AuditSealerService> logger,
    bool migrator,
    Type contextType) : BackgroundService
{
    private const string Origin = "audit-sealer";
    private const string Heartbeat = "yaf.audit-sealer";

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
                        await SealEveryIntervalAsync(scope.ServiceProvider, stoppingToken).ConfigureAwait(false);
                    }
                }
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException && stoppingToken.IsCancellationRequested)
        {
            // The host stops; the rows not yet sealed are sealed by the next start. Any other exception is logged here by its type, since the
            // host would log its message, which may hold a value of a row (12 §2 rule 3).
            if (exception is not OperationCanceledException)
            {
                Log.SealerFailed(logger, LogLevel.Error, $"stopping failed with {exception.GetType()}");
            }
        }
    }

    private async Task SealEveryIntervalAsync(IServiceProvider scope, CancellationToken stoppingToken)
    {
        var sealer = scope.GetRequiredService<IAuditSealer>();
        var context = (YafDbContext)scope.GetRequiredService(contextType);
        var recorder = scope.GetRequiredService<ISecurityEventRecorder>();
        var heartbeat = heartbeats.Register(Heartbeat, options.Value.SealInterval);
        using var timer = new PeriodicTimer(options.Value.SealInterval, timeProvider);
        do
        {
            heartbeat.Beat();
            await RunAsync(
                    () => sealer is AuditChainSealer chain ? chain.SealAsync(heartbeat.Beat, stoppingToken) : sealer.SealAsync(stoppingToken),
                    "a run",
                    stoppingToken)
                .ConfigureAwait(false);
            await RunAsync(() => monitor.MeasureAsync(context, recorder, stoppingToken), "measuring the unsealed rows", stoppingToken)
                .ConfigureAwait(false);
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }

    private async Task RunAsync(Func<Task> step, string name, CancellationToken stoppingToken)
    {
        try
        {
            await step().ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException && !stoppingToken.IsCancellationRequested)
        {
            // The message of a database error may hold a value of a row (12 §2 rule 3), so only the type is logged.
            Log.SealerFailed(logger, LogLevel.Error, $"{name} failed with {exception.GetType()}");
        }
    }

    private static partial class Log
    {
        [LoggerMessage(EventId = TelemetryCatalog.SealerFailed, EventName = nameof(TelemetryCatalog.SealerFailed), Message = "The audit sealer did not seal: {Reason}")]
        public static partial void SealerFailed(ILogger logger, LogLevel level, string reason);
    }
}
