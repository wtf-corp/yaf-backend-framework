using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace YAF.Infrastructure.Jobs.Cron;

// The three checks of Cron:Jobs that need the registered cron jobs (07 §3, startup validation; plan 0032, T30; plan 0034, T22): every
// configured name has a cron job, every configured expression parses, and every cron job without a default schedule has a configured one or
// is disabled. As an IValidateOptions<CronOptions> they run when the host starts and on every reload, so a reload that breaks one is rejected
// and the previous schedule stays (10 §1 rule 6). Each failure names its key, never the value. A migrator runs no trigger and is not checked. The registry is resolved on the first validation: a CronJobRegistration service it refuses is reported
// by CronStartupCheck.
internal sealed class CronConfigurationValidator(IServiceProvider services, bool migrator) : IValidateOptions<CronOptions>
{
    public ValidateOptionsResult Validate(string? name, CronOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (migrator)
        {
            return ValidateOptionsResult.Skip;
        }

        CronRegistry registry;
        try
        {
            registry = services.GetRequiredService<CronRegistry>();
        }
        catch (InvalidOperationException)
        {
            return ValidateOptionsResult.Skip;
        }

        var jobs = registry.Jobs.Select(job => job.Name).ToHashSet(StringComparer.Ordinal);
        List<string> failures = [];
        foreach (var job in registry.Jobs)
        {
            options.Jobs.TryGetValue(job.Name, out var configured);
            if (job.DefaultSchedule is null && configured is not ({ Schedule: not null } or { Enabled: false }))
            {
                failures.Add($"Cron:Jobs:{job.Name}: cron job {job.CronJobType} has no default schedule; configure one, or set Enabled to false.");
            }
        }

        foreach (var (job, configured) in options.Jobs)
        {
            if (!jobs.Contains(job))
            {
                failures.Add($"Cron:Jobs:{job}: no cron job has this name; register it, or remove the entry.");
            }

            if (configured?.Schedule is { } schedule && !CronSchedule.TryParse(schedule, out _, out _))
            {
                failures.Add($"Cron:Jobs:{job}: the schedule does not parse; a cron expression has five fields, or six with seconds first.");
            }
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
