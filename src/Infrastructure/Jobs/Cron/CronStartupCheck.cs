using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using YAF.Application.Configuration;

namespace YAF.Infrastructure.Jobs.Cron;

// The checks of the cron jobs that run once, when the host starts (07 §3, startup validation; 10 §1, fail at startup; plan 0032, T30). It
// builds the registry, so that a CronJobRegistration service it refuses stops the start as an assembly's cron job does; every enabled cron job
// has a configured schedule or a default one; and every default schedule parses. The configured names and expressions are checked by
// CronConfigurationValidator, also on reload; a value it refuses is reported there, and this check then reports nothing more. A migrator runs
// no trigger and is not checked.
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
        CronOptions options;
        try
        {
            registry = services.GetRequiredService<CronRegistry>();
            options = services.GetRequiredService<IOptionsMonitor<CronOptions>>().CurrentValue;
        }
        catch (OptionsValidationException)
        {
            return ValueTask.FromResult(StartupCheckResult.Ok());
        }
        catch (InvalidOperationException exception)
        {
            return ValueTask.FromResult(StartupCheckResult.Failed(exception.Message));
        }

        List<string> failures = [];
        foreach (var job in registry.Jobs)
        {
            options.Jobs.TryGetValue(job.Name, out var configured);
            if (job.DefaultSchedule is null && configured is not ({ Schedule: not null } or { Enabled: false }))
            {
                failures.Add($"Cron:Jobs:{job.Name}: cron job {job.CronJobType} has no default schedule; configure one, or set Enabled to false.");
            }
            else if (job.DefaultSchedule is { } schedule && !CronSchedule.TryParse(schedule, out _, out _))
            {
                failures.Add($"Cron job {job.Name} ({job.CronJobType}): its default schedule does not parse; give it a cron expression of five "
                    + "fields, or six with seconds first.");
            }
        }

        return ValueTask.FromResult(failures.Count == 0 ? StartupCheckResult.Ok() : StartupCheckResult.Failed(string.Join(" ", failures)));
    }
}
