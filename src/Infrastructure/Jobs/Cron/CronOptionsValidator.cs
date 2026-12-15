using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Options;

namespace YAF.Infrastructure.Jobs.Cron;

// The generated validator that AddYafOptions requires: the time zone, the durations and the entries of Cron:Jobs. The check that the
// catch-up window is at least a tick is JobsOptionsRegistration's, since it reads two members; whether a name has a cron job and an
// expression parses is checked with the registered jobs (07 §3).
[OptionsValidator]
internal sealed partial class CronOptionsValidator : IValidateOptions<CronOptions>;

// The annotation of CronOptions.TimeZone. The message names the key, never the value.
[AttributeUsage(AttributeTargets.Property)]
internal sealed class KnownTimeZoneAttribute() : ValidationAttribute("Cron:TimeZone: a time zone the host knows, such as UTC or Europe/Berlin.")
{
    public override bool IsValid(object? value) =>
        value is string zone && !string.IsNullOrWhiteSpace(zone) && TimeZoneInfo.TryFindSystemTimeZoneById(zone, out _);
}

// The annotation of CronOptions.Jobs: an entry given with no value at all binds as no job.
[AttributeUsage(AttributeTargets.Property)]
internal sealed class ValidCronJobsAttribute() : ValidationAttribute("Cron:Jobs: each entry is a cron expression or a section with Schedule and Enabled.")
{
    public override bool IsValid(object? value) => value is not IDictionary<string, CronJobOptions> jobs || jobs.Values.All(job => job is not null);
}
