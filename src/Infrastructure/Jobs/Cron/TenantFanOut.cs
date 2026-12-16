using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Context;
using YAF.Application.Jobs;
using YAF.Application.UnitOfWork;
using YAF.Core.Ids;
using YAF.Core.Results;

namespace YAF.Infrastructure.Jobs.Cron;

// CronContext.ForEachTenantAsync (07 §3; 04 §7; 09 §4 item 8; plan 0032, Q5 and T29): the one way application code reaches another tenant's
// context. Each tenant gets a DI scope of its own whose context has that tenant and keeps the cron job's actor and correlation id, with origin
// cron and no initiator, and the delegate runs in that scope's unit of work with that scope's scheduler. No elevation is opened: the cron job's
// own elevation belongs to its scope and does not reach these. A list with the empty tenant id is refused before any tenant runs. A tenant
// that fails rolls back alone: the others go on and commit, and the fan-out then throws, so the cron job fails and is tried again.
internal sealed class TenantFanOut(IServiceScopeFactory scopes, Principal actor, CorrelationId correlationId)
{
    public async ValueTask RunAsync(
        IReadOnlyCollection<TenantId> tenants, Func<TenantId, IJobScheduler, CancellationToken, ValueTask> schedule, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(tenants);
        ArgumentNullException.ThrowIfNull(schedule);
        if (tenants.Contains(TenantId.From(Guid.Empty)))
        {
            throw new ArgumentException("The empty tenant id is no tenant: list only the tenants to fan out to.", nameof(tenants));
        }

        List<Exception>? failures = null;
        foreach (var tenant in tenants.Distinct())
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                await RunAsync(tenant, schedule, ct).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException && !(exception is OperationCanceledException && ct.IsCancellationRequested))
            {
                (failures ??= []).Add(exception);
            }
        }

        if (failures is not null)
        {
            throw new AggregateException($"The fan-out failed for {failures.Count} tenants; the others committed.", failures);
        }
    }

    private async Task RunAsync(TenantId tenant, Func<TenantId, IJobScheduler, CancellationToken, ValueTask> schedule, CancellationToken ct)
    {
        var scope = scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var provider = scope.ServiceProvider;
            var seed = new ExecutionContextSeed(tenant, actor, null, correlationId, CronExecution.Origin);
            using (provider.GetRequiredService<IExecutionContextScopeFactory>().Begin(seed))
            {
                var scheduler = provider.GetRequiredService<IJobScheduler>();
                var result = await provider.GetRequiredService<IUnitOfWork>().ExecuteAsync(
                    async token =>
                    {
                        await schedule(tenant, scheduler, token).ConfigureAwait(false);
                        return Result.Success();
                    },
                    ct).ConfigureAwait(false);
                if (result.IsFailure)
                {
                    throw new InvalidOperationException(
                        $"The unit of work of a tenant of the fan-out failed with {string.Join(", ", result.Errors.Select(error => error.Code).Distinct())}.");
                }
            }
        }
    }
}
