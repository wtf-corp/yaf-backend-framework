using System.Globalization;
using YAF.Infrastructure.Jobs.Cron;

namespace Infrastructure.Tests.Jobs;

// 07 §3 (catch-up); plan 0034, T24 (#1719: a very large Cron:CatchUpWindow stopped every cron job).
public sealed class DueOccurrencesTests
{
    [Fact]
    public void CatchUpWindowLongerThanTheCalendar_DoesNotThrow()
    {
        var hourly = CronSchedule.Parse("0 * * * *");

        var (trigger, skipped) = DueOccurrences.Between(
            hourly, TimeZoneInfo.Utc, At("2027-05-10T00:00:00+00:00"), At("2027-05-10T03:30:00+00:00"), TimeSpan.MaxValue);

        trigger.Should().Be(At("2027-05-10T03:00:00+00:00"));
        skipped.Should().Equal(At("2027-05-10T01:00:00+00:00"), At("2027-05-10T02:00:00+00:00"));
    }

    [Fact]
    public void CatchUpWindow_SkipsWhatIsOlderThanIt()
    {
        var daily = CronSchedule.Parse("0 2 * * *");
        var after = At("2027-05-10T00:00:00+00:00");

        var (lateTrigger, lateSkipped) = DueOccurrences.Between(
            daily, TimeZoneInfo.Utc, after, At("2027-05-10T04:00:00+00:00"), TimeSpan.FromHours(1));
        var (onTimeTrigger, onTimeSkipped) = DueOccurrences.Between(
            daily, TimeZoneInfo.Utc, after, At("2027-05-10T02:30:00+00:00"), TimeSpan.FromHours(1));

        lateTrigger.Should().BeNull();
        lateSkipped.Should().Equal(At("2027-05-10T02:00:00+00:00"));
        onTimeTrigger.Should().Be(At("2027-05-10T02:00:00+00:00"));
        onTimeSkipped.Should().BeEmpty();
    }

    private static DateTimeOffset At(string value) => DateTimeOffset.Parse(value, CultureInfo.InvariantCulture);
}
