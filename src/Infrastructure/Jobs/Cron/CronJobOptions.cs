using System.ComponentModel;
using System.Globalization;

namespace YAF.Infrastructure.Jobs.Cron;

/// <summary>
/// The schedule of one cron job, bound from <c>Cron:Jobs:&lt;name&gt;</c> (<c>07</c> §3): either a cron expression given as the key's value,
/// or a section with <c>Schedule</c> and <c>Enabled</c>.
/// </summary>
[TypeConverter(typeof(ScheduleConverter))]
public sealed class CronJobOptions
{
    /// <summary>
    /// Gets or sets the cron expression, five or six fields (key <c>Cron:Jobs:&lt;name&gt;:Schedule</c>, or the value of
    /// <c>Cron:Jobs:&lt;name&gt;</c>). The default is none: the job's default schedule.
    /// </summary>
    public string? Schedule { get; set; }

    /// <summary>Gets or sets whether the job is triggered (key <c>Cron:Jobs:&lt;name&gt;:Enabled</c>). The default is <see langword="true"/>.</summary>
    public bool Enabled { get; set; } = true;

    // Lets the configuration binder read "Cron:Jobs:<name>": "<expression>" as a job with that schedule.
    internal sealed class ScheduleConverter : TypeConverter
    {
        public override bool CanConvertFrom(ITypeDescriptorContext? context, Type sourceType) =>
            sourceType == typeof(string) || base.CanConvertFrom(context, sourceType);

        public override object? ConvertFrom(ITypeDescriptorContext? context, CultureInfo? culture, object value) =>
            value is string schedule ? new CronJobOptions { Schedule = schedule } : base.ConvertFrom(context, culture, value);
    }
}
