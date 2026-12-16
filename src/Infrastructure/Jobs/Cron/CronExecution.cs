using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Context;
using YAF.Application.Jobs;
using YAF.Application.Scheduling;
using YAF.Core.Ids;

namespace YAF.Infrastructure.Jobs.Cron;

// Runs an occurrence of a cron job (07 §3; 04 §7; plan 0032, "Who a job runs as" and T29): a row of queue cron, which only the trigger writes,
// named after the cron job, without a tenant, its payload the occurrence's instant. JobExecution begins its scope as
// Principal.System("cron:<name>") with origin cron, no tenant and no initiator, and runs the work prepared here through the reduced pipeline,
// so a request the cron job dispatches runs the full pipeline and only a [SystemOnly] one passes. The cron job gets its name, the occurrence
// and the fan-out to tenants (TenantFanOut) as its CronContext. A name no cron job of the host has is a failure, as a job's is.
internal static class CronExecution
{
    public const string Queue = "cron";
    public const string Origin = "cron";

    public static Principal Actor(string name) => Principal.System($"cron:{name}");

    public static JobExecution.Work Prepare(IServiceProvider scope, StoredJob job)
    {
        var registration = scope.GetRequiredService<CronRegistry>().Jobs.FirstOrDefault(cron => cron.Name == job.Name)
            ?? throw new InvalidOperationException(
                $"No cron job of this host is named {job.Name}: register it in AddYafJobs, or deploy the rename after its queue has drained.");
        var occurrence = new Occurrence(ScheduledFor(job.Payload));
        var context = new Context(job.Name, occurrence.ScheduledFor,
            new TenantFanOut(scope.GetRequiredService<IServiceScopeFactory>(), Actor(job.Name), job.CorrelationId));
        return new JobExecution.Work(occurrence, registration.CronJobType, token => registration.InvokeAsync(scope, context, token));
    }

    // The trigger writes {"scheduledFor":"<UTC, to the millisecond>"}.
    private static DateTimeOffset ScheduledFor(string payload)
    {
        using var document = JsonDocument.Parse(payload);
        return document.RootElement.GetProperty("scheduledFor").GetDateTimeOffset();
    }

    // What the input guard of the pipeline reads: the occurrence has no string.
    private sealed record Occurrence(DateTimeOffset ScheduledFor);

    private sealed class Context(string name, DateTimeOffset scheduledFor, TenantFanOut fanOut) : CronContext
    {
        public override string Name => name;

        public override DateTimeOffset ScheduledFor => scheduledFor;

        public override ValueTask ForEachTenantAsync(
            IReadOnlyCollection<TenantId> tenants, Func<TenantId, IJobScheduler, CancellationToken, ValueTask> schedule, CancellationToken ct) =>
            fanOut.RunAsync(tenants, schedule, ct);
    }
}
