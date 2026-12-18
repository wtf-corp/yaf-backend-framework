using YAF.Application.Jobs;
using YAF.Application.Scheduling;
using YAF.Core.Ids;
using YAF.Testing;

namespace YAF.Samples.Conference.Catalog.Application.Tests.Sessions.CloseFinishedSessions;

/// <summary>A cron context that runs the fan-out's delegate once per tenant with a recording scheduler of that tenant's own.</summary>
internal sealed class RecordingCronContext : CronContext
{
    private readonly Dictionary<TenantId, RecordingJobScheduler> _tenants = [];

    public override string Name => "catalog.close-finished-sessions";

    public override DateTimeOffset ScheduledFor { get; } = new(2027, 5, 12, 18, 0, 0, TimeSpan.Zero);

    /// <summary>Gets each tenant the fan-out reached, with what was scheduled in it, over every run.</summary>
    public IReadOnlyDictionary<TenantId, RecordingJobScheduler> Tenants => _tenants;

    public override async ValueTask ForEachTenantAsync(
        IReadOnlyCollection<TenantId> tenants, Func<TenantId, IJobScheduler, CancellationToken, ValueTask> schedule, CancellationToken ct)
    {
        foreach (var tenant in tenants)
        {
            if (!_tenants.TryGetValue(tenant, out var jobs))
            {
                _tenants[tenant] = jobs = new RecordingJobScheduler();
            }

            await schedule(tenant, jobs, ct).ConfigureAwait(false);
        }
    }
}
