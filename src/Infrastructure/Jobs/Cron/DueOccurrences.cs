namespace YAF.Infrastructure.Jobs.Cron;

// What one tick does with the occurrences of a cron job after the last recorded one (07 §3, catch-up; plan 0032, "Cron"): of the occurrences up
// to now only the latest is triggered, and only when it is within Cron:CatchUpWindow; every other one is recorded as skipped.
internal static class DueOccurrences
{
    public static (DateTimeOffset? Trigger, IReadOnlyList<DateTimeOffset> Skipped) Between(
        CronSchedule schedule, TimeZoneInfo zone, DateTimeOffset after, DateTimeOffset now, TimeSpan catchUpWindow)
    {
        var skipped = new List<DateTimeOffset>();
        DateTimeOffset? latest = null;

        // A last occurrence after now, recorded by an instance whose clock runs ahead, leaves nothing due yet.
        foreach (var occurrence in after < now ? schedule.Between(after, now, zone) : [])
        {
            if (latest is { } earlier)
            {
                skipped.Add(earlier);
            }

            latest = occurrence;
        }

        if (latest is { } last && last < now - catchUpWindow)
        {
            skipped.Add(last);
            latest = null;
        }

        return (latest, skipped);
    }
}
