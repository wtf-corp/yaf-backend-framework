using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Options;

namespace YAF.Application.Scheduling;

// The generated validator that AddYafOptions requires: the start, the end and the time zone are each required, and the zone is one the host
// knows. There is no default zone (07 §2).
[OptionsValidator]
internal sealed partial class QuietHoursOptionsValidator : IValidateOptions<QuietHoursOptions>;

// The annotation of QuietHoursOptions.TimeZone beside [Required]. The message names the key, never the value.
[AttributeUsage(AttributeTargets.Property)]
internal sealed class KnownQuietHoursTimeZoneAttribute()
    : ValidationAttribute("QuietHours:TimeZone: a time zone the host knows, such as Europe/Berlin.")
{
    public override bool IsValid(object? value) =>
        value is string zone && !string.IsNullOrWhiteSpace(zone) && TimeZoneInfo.TryFindSystemTimeZoneById(zone, out _);
}
