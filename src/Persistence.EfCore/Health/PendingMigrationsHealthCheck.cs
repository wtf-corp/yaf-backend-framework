using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace YAF.Persistence.EfCore.Health;

// Startup and readiness of one context (05 §9, 12 §6): unhealthy while a migration of the context's assembly is not in the migration history.
// EF Core reads the history through a connection of a context resolved in a scope of its own, so as the role the service runs as, which may
// only SELECT it; it creates and locks nothing. A failure writes no description, exception or data: the provider's message may name the
// host, the port or the user. A check cut off by its timeout fails the same way.
internal sealed class PendingMigrationsHealthCheck(IServiceScopeFactory scopes, Type contextType) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        var scope = scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var database = ((DbContext)scope.ServiceProvider.GetRequiredService(contextType)).Database;
            try
            {
                var pending = await database.GetPendingMigrationsAsync(cancellationToken).ConfigureAwait(false);
                return pending.Any() ? new HealthCheckResult(context.Registration.FailureStatus) : HealthCheckResult.Healthy();
            }
            catch (Exception exception) when (exception is DbException
                || (exception is OperationCanceledException && cancellationToken.IsCancellationRequested))
            {
                return new HealthCheckResult(context.Registration.FailureStatus);
            }
        }
    }
}
