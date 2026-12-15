using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using YAF.Application.Configuration;
using YAF.Infrastructure.Jobs.Cron;

namespace YAF.Infrastructure.Jobs;

// The two sections of jobs and cron (10 §2; 07 §1.1, §3; plan 0032, T13). Jobs is fixed for the process; Cron is reloadable, so the trigger
// reads a changed schedule from the next tick and an invalid reload keeps the last valid value (10 §1 rule 6).
internal static class JobsOptionsRegistration
{
    internal static void Add(IServiceCollection services)
    {
        if (services.Any(descriptor => descriptor.ImplementationInstance is YafOptionsSection { OptionsType: var type } && type == typeof(CronOptions)))
        {
            return;
        }

        services.AddYafOptions<JobsOptions>("Jobs");
        services.AddYafOptions<CronOptions>("Cron", reloadable: true)
            .Validate(static options => options.CatchUpWindow >= options.TickInterval, "Cron:CatchUpWindow: at least Cron:TickInterval.");
        services.AddSingleton<IConfigureOptions<CronOptions>>(provider => new ConfigureNamedOptions<CronOptions>(
            Options.DefaultName, options => AddSchedulesGivenAsStrings(provider.GetService<IConfiguration>(), options)));
    }

    // Runs after the binder, which skips "Cron:Jobs:<name>": "<expression>". A job given both ways, such as a string in appsettings.json and
    // Cron:Jobs:<name>:Enabled from a later provider, takes the section's keys over the string (review of #1765).
    private static void AddSchedulesGivenAsStrings(IConfiguration? configuration, CronOptions options)
    {
        foreach (var entry in configuration?.GetSection("Cron:Jobs").GetChildren() ?? [])
        {
            if (entry.Value is not { Length: > 0 } schedule)
            {
                continue;
            }

            if (!options.Jobs.TryGetValue(entry.Key, out var job) || job is null)
            {
                options.Jobs[entry.Key] = job = new CronJobOptions();
            }

            job.Schedule ??= schedule;
        }
    }
}
