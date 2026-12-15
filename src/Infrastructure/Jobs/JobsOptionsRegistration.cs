using Microsoft.Extensions.DependencyInjection;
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
    }
}
