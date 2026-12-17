using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Configuration;

namespace YAF.Infrastructure.Jobs.Cron;

// The checks of the cron jobs that run once, when the host starts (07 §3, startup validation; 10 §1, fail at startup; plan 0032, T30). It
// builds the registry, so that a CronJobRegistration service it refuses stops the start as an assembly's cron job does; and every default
// schedule parses. The configured names and expressions, and a schedule for every enabled cron job without a default one, are checked by
// CronConfigurationValidator, also on reload (plan 0034, T22). A migrator runs no trigger and is not checked.
internal sealed class CronStartupCheck(IServiceProvider services, bool migrator) : IStartupCheck
{
    public string Name => "cron";

    public ValueTask<StartupCheckResult> RunAsync(CancellationToken ct)
    {
        if (migrator)
        {
            return ValueTask.FromResult(StartupCheckResult.Ok());
        }

        CronRegistry registry;
        try
        {
            registry = services.GetRequiredService<CronRegistry>();
        }
        catch (InvalidOperationException exception)
        {
            return ValueTask.FromResult(StartupCheckResult.Failed(exception.Message));
        }

        List<string> failures = [];
        foreach (var job in registry.Jobs)
        {
            if (job.DefaultSchedule is { } schedule && !CronSchedule.TryParse(schedule, out _, out _))
            {
                failures.Add($"Cron job {job.Name} ({job.CronJobType}): its default schedule does not parse; give it a cron expression of five "
                    + "fields, or six with seconds first.");
            }
        }

        return ValueTask.FromResult(failures.Count == 0 ? StartupCheckResult.Ok() : StartupCheckResult.Failed(string.Join(" ", failures)));
    }
}
