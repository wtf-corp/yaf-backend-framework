using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using YAF.Application.Context;
using YAF.Core.Ids;

namespace YAF.Persistence.EfCore.Events;

/// <summary>
/// Inserts the events the <see cref="SecurityEventStore"/> queued into <c>yaf_security_events</c> every second and at shutdown (<c>05</c> §8;
/// plan 0023, Q4): in batches, each in a transaction of its own, in a scope of its own as the system principal. A hosted singleton that
/// takes no scoped service.
/// </summary>
/// <remarks>
/// It does not run in a migrator, a host that runs <c>MigratorWorker&lt;TDbContext&gt;</c>, nor in a host without the execution context
/// services of <c>AddYafApplication</c>, where it logs once (event 2010) that security events are not stored. A batch that fails is logged
/// with event 2010, by its size and the exception's type, never its message, and is not retried. It opens no cross-tenant elevation: the
/// table is shared across tenants, and an elevation would record events of its own.
/// </remarks>
/// <typeparam name="TContext">The context that stores the security events.</typeparam>
internal sealed class SecurityEventWriterService<TContext>(
    SecurityEventStore store,
    IServiceScopeFactory scopes,
    IServiceProviderIsService services,
    TimeProvider timeProvider,
    ILogger<SecurityEventWriterService<TContext>> logger,
    bool migrator) : BackgroundService
    where TContext : YafDbContext
{
    private const int BatchSize = 500;
    private const string Origin = "security-events";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // The migrator writes no security events of its own and leaves the queue to the service.
        if (migrator)
        {
            return;
        }

        if (!services.IsService(typeof(IExecutionContextScopeFactory)))
        {
            SecurityEventStore.Log.NotStored(logger, LogLevel.Warning, "the host has no execution context services; call AddYafApplication");
            return;
        }

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1), timeProvider);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                await WriteQueuedAsync().ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The host stops: what is queued is written below.
        }

        await WriteQueuedAsync().ConfigureAwait(false);
    }

    // Writes until the queue is empty. A write is not cancelled, so that a batch is never lost half-way; the host's shutdown timeout bounds it.
    private async Task WriteQueuedAsync()
    {
        List<SecurityEventRow> batch = [];
        while (true)
        {
            batch.Clear();
            while (batch.Count < BatchSize && store.Reader.TryRead(out var securityEvent))
            {
                batch.Add(SecurityEventStore.Row(securityEvent));
            }

            if (batch.Count == 0)
            {
                return;
            }

            await WriteAsync(batch).ConfigureAwait(false);
        }
    }

    private async Task WriteAsync(List<SecurityEventRow> batch)
    {
        try
        {
            var scope = scopes.CreateAsyncScope();
            await using (scope.ConfigureAwait(false))
            {
                var seed = new ExecutionContextSeed(null, Principal.System(Origin), null, CorrelationId.New(), Origin);
                using (scope.ServiceProvider.GetRequiredService<IExecutionContextScopeFactory>().Begin(seed))
                {
                    var db = scope.ServiceProvider.GetRequiredService<TContext>();
                    db.AddRange(batch);
                    await db.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
                }
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // The message of a database error may hold a value of the row (12 §2 rule 3), so only the type is logged.
            SecurityEventStore.Log.NotStored(logger, LogLevel.Error, $"a batch of {batch.Count} failed with {exception.GetType()}");
        }
    }
}
