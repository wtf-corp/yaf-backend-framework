using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace YAF.Persistence.EfCore.Health;

// Readiness of one context's database (12 §6): SELECT 1 through the connection of a context resolved in a scope of its own, so as the role
// the service runs as. The command bypasses EF Core's interceptors and reads no table. A failure writes no description, exception or data:
// the provider's message may name the host, the port or the user. A check cut off by its timeout fails the same way.
internal sealed class DatabaseHealthCheck(IServiceScopeFactory scopes, Type contextType) : IHealthCheck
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
                await database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
                var command = database.GetDbConnection().CreateCommand();
                await using (command.ConfigureAwait(false))
                {
                    command.CommandText = "SELECT 1";
                    await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
                }

                return HealthCheckResult.Healthy();
            }
            catch (Exception exception) when (exception is DbException
                || (exception is OperationCanceledException && cancellationToken.IsCancellationRequested))
            {
                return new HealthCheckResult(context.Registration.FailureStatus);
            }
            finally
            {
                await database.CloseConnectionAsync().ConfigureAwait(false);
            }
        }
    }
}
