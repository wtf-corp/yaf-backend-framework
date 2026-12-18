using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Application.Security;
using YAF.Application.Telemetry;
using YAF.Core.Ids;
using YAF.Infrastructure.Workers;

namespace YAF.Persistence.EfCore.Audit;

/// <summary>
/// Runs the <see cref="IAuditSealer"/> on the one instance that holds the lock <c>yaf.audit-sealer</c> (<c>05</c> §7; <c>07</c> §4, amendment
/// of 2026-12-17; plan 0033, Q1). A singleton worker that takes no scoped service and does no work in its constructor, since the worker host's
/// start check builds every worker. Its one run lasts as long as the lock is held. It opens one scope, as the system principal, and one
/// standing cross-tenant elevation in it (<c>elevation.started</c>, reason <c>audit-sealer</c>, once per run; <c>09</c> §1 S7), and seals at
/// its start and then every <see cref="AuditOptions.SealInterval"/> in that scope, each batch in a transaction of its own with a cleared change
/// tracker, until its token is cancelled because the lock is lost or the host stops. After each pass it measures the unsealed rows into the
/// <see cref="UnsealedAuditMonitor"/>, so only the holder reports a backlog; when the run ends the monitor reports none. The worker host beats
/// the heartbeat <c>yaf.singleton.yaf.audit-sealer</c> while the run goes on.
/// </summary>
/// <remarks>
/// The worker host runs no worker in a migrator. In a host without the execution context services of <c>AddYafApplication</c> a run returns at
/// once, and the first logs (event 2007) that it does not seal. A pass that fails is logged with event 2007 by the exception's type, never its
/// message, and the next pass starts at the next interval; the rows stay unsealed until then. An exception while the run is cancelled is logged
/// the same way and does not reach the worker host.
/// </remarks>
internal sealed partial class AuditSealerWorker<TContext>(
    IServiceScopeFactory scopes,
    IServiceProviderIsService services,
    IOptions<AuditOptions> options,
    TimeProvider timeProvider,
    ILogger<AuditSealerWorker<TContext>> logger) : ISingletonWorker
    where TContext : YafDbContext
{
    private const string Origin = "audit-sealer";

    private int _saidItDoesNotSeal;

    public string Name => "yaf.audit-sealer";

    // The pause before the next run on this instance once a run has ended: when the lock is lost, when the run fails to open its scope or
    // elevation, and at once in a host without the execution context services.
    public TimeSpan Interval => options.Value.SealInterval;

    public async ValueTask RunAsync(CancellationToken ct)
    {
        if (!services.IsService(typeof(IExecutionContextScopeFactory)))
        {
            if (Interlocked.Exchange(ref _saidItDoesNotSeal, 1) == 0)
            {
                Log.SealerFailed(logger, LogLevel.Warning, "the host has no execution context services; call AddYafApplication");
            }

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
                    var elevation = await scope.ServiceProvider.GetRequiredService<ITenantElevation>().CrossTenantAsync(Origin, ct)
                        .ConfigureAwait(false);
                    await using (elevation.ConfigureAwait(false))
                    {
                        await SealEveryIntervalAsync(scope.ServiceProvider, ct).ConfigureAwait(false);
                    }
                }
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException && ct.IsCancellationRequested)
        {
            // The lock is lost or the host stops; the rows not yet sealed are sealed by the next holder. Any other exception is logged here by
            // its type, since the worker host would log it as a failure of the worker (12 §2 rule 3).
            if (exception is not OperationCanceledException)
            {
                Log.SealerFailed(logger, LogLevel.Error, $"stopping failed with {exception.GetType()}");
            }
        }
    }

    private async Task SealEveryIntervalAsync(IServiceProvider scope, CancellationToken stoppingToken)
    {
        var sealer = scope.GetRequiredService<IAuditSealer>();
        var context = scope.GetRequiredService<TContext>();
        var recorder = scope.GetRequiredService<ISecurityEventRecorder>();
        var monitor = scope.GetRequiredService<UnsealedAuditMonitor>();
        using var timer = new PeriodicTimer(options.Value.SealInterval, timeProvider);
        try
        {
            do
            {
                await RunAsync(() => sealer.SealAsync(stoppingToken), "a run", stoppingToken).ConfigureAwait(false);
                await RunAsync(() => monitor.MeasureAsync(context, recorder, stoppingToken), "measuring the unsealed rows", stoppingToken)
                    .ConfigureAwait(false);
            }
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
        }
        finally
        {
            // Only the holder reports a backlog; the next holder measures its own.
            monitor.Reset();
        }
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
