using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using YAF.Infrastructure.Messaging.Transports;

namespace YAF.Infrastructure.Messaging.Health;

// Readiness of the broker (12 §6): the transport's own check, such as a ping. A transport that is not healthy, cannot be resolved or throws
// fails readiness; one that reports degraded degrades it. Outside Development the result carries no description, and in no environment an
// exception or data: a broker's message may name its host or user. A migrator host resolves no transport and checks nothing.
internal sealed class TransportHealthCheck(IServiceProvider services, bool migrator, bool development) : IHealthCheck
{
    internal const string Name = "yaf.messaging.transport";

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (migrator)
        {
            return HealthCheckResult.Healthy();
        }

        HealthCheckResult result;
        try
        {
            result = await services.GetRequiredService<IMessageTransport>().CheckHealthAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return new HealthCheckResult(context.Registration.FailureStatus);
        }

        var status = result.Status == HealthStatus.Unhealthy ? context.Registration.FailureStatus : result.Status;
        return new HealthCheckResult(status, development ? result.Description : null);
    }
}
