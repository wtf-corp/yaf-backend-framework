using System.Globalization;
using YAF.Infrastructure.Jobs.Cron;

namespace Infrastructure.Tests.Jobs;

// 07 §3 (expressions, daylight saving), §5 item 3; plan 0032, T17; research §1. The tables are written from the rules of Cronos's README
// for Europe/Warsaw: on 2027-03-28 the clocks go from 02:00 +01:00 to 03:00 +02:00, on 2027-10-31 from 03:00 +02:00 back to 02:00 +01:00.
public sealed class CronScheduleTests
{
    private static readonly TimeZoneInfo s_warsaw = TimeZoneInfo.FindSystemTimeZoneById("Europe/Warsaw");

    [Fact]
    public void Occurrences_AcrossTheSpringChange_MatchTheTable()
    {
        var daily = CronSchedule.Parse("30 2 * * *");
        var interval = CronSchedule.Parse("0 */30 * * * *");

        var days = daily.Between(At("2027-03-27T00:00:00+01:00"), At("2027-03-29T23:59:00+02:00"), s_warsaw);
        var night = interval.Between(At("2027-03-28T01:00:00+01:00"), At("2027-03-28T04:00:00+02:00"), s_warsaw);

        days.Should().Equal(At("2027-03-27T02:30:00+01:00"), At("2027-03-28T03:00:00+02:00"), At("2027-03-29T02:30:00+02:00"));
        night.Should().Equal(
            At("2027-03-28T01:30:00+01:00"), At("2027-03-28T03:00:00+02:00"), At("2027-03-28T03:30:00+02:00"), At("2027-03-28T04:00:00+02:00"));
    }

    [Fact]
    public void Occurrences_AcrossTheAutumnChange_MatchTheTable()
    {
        var daily = CronSchedule.Parse("30 2 * * *");
        var interval = CronSchedule.Parse("*/30 * * * *");

        var days = daily.Between(At("2027-10-30T00:00:00+02:00"), At("2027-11-01T23:59:00+01:00"), s_warsaw);
        var night = interval.Between(At("2027-10-31T01:00:00+02:00"), At("2027-10-31T03:30:00+01:00"), s_warsaw);

        days.Should().Equal(At("2027-10-30T02:30:00+02:00"), At("2027-10-31T02:30:00+02:00"), At("2027-11-01T02:30:00+01:00"));
        night.Should().Equal(
            At("2027-10-31T01:30:00+02:00"), At("2027-10-31T02:00:00+02:00"), At("2027-10-31T02:30:00+02:00"),
            At("2027-10-31T02:00:00+01:00"), At("2027-10-31T02:30:00+01:00"), At("2027-10-31T03:00:00+01:00"), At("2027-10-31T03:30:00+01:00"));
    }

    [Fact]
    public void FiveFields_AndSixWithSeconds_Parse()
    {
        var minutes = CronSchedule.Parse("*/15 * * * *");
        var seconds = CronSchedule.Parse("*/20 * * * * *");

        var nextMinute = minutes.Next(At("2027-01-01T10:07:00Z"), TimeZoneInfo.Utc);
        var nextSecond = seconds.Next(At("2027-01-01T10:00:05Z"), TimeZoneInfo.Utc);

        (nextMinute, nextSecond).Should().Be((At("2027-01-01T10:15:00Z"), At("2027-01-01T10:00:20Z")));
    }

    // 2027-01-01 is a Friday.
    [Theory]
    [InlineData("0 9,17 * * 1-5", "2027-01-01T09:00:00Z")]
    [InlineData("0 8-18/2 * * *", "2027-01-01T08:00:00Z")]
    [InlineData("0 0 L * ?", "2027-01-31T00:00:00Z")]
    [InlineData("0 0 16W * ?", "2027-01-15T00:00:00Z")]
    [InlineData("0 0 ? * 5#2", "2027-01-08T00:00:00Z")]
    [InlineData("0 0 ? * 5L", "2027-01-29T00:00:00Z")]
    [InlineData("0 0 * * 7", "2027-01-03T00:00:00Z")]
    [InlineData("0 0 * * THU", "2027-01-07T00:00:00Z")]
    [InlineData("0 0 * * SUN-TUE", "2027-01-03T00:00:00Z")]
    public void ListsRangesStepsLWHashAndQuestionMark_Parse(string expression, string expected)
    {
        var schedule = CronSchedule.Parse(expression);

        var next = schedule.Next(At("2027-01-01T00:00:00Z"), TimeZoneInfo.Utc);

        next.Should().Be(At(expected));
    }

    [Theory]
    [InlineData("H * * * *")]
    [InlineData("0 H * * * *")]
    [InlineData("H/15 * * * *")]
    [InlineData("@hourly")]
    [InlineData("@daily")]
    public void JitterAndMacros_AreRefused(string expression)
    {
        var parsed = CronSchedule.TryParse(expression, out var schedule, out var reason);

        (parsed, schedule).Should().Be((false, null));
        reason.Should().NotBeNullOrWhiteSpace();
        FluentActions.Invoking(() => CronSchedule.Parse(expression)).Should().Throw<FormatException>();
    }

    [Theory]
    [InlineData("every day at noon")]
    [InlineData("* * * *")]
    [InlineData("* * * * * * *")]
    [InlineData("61 * * * *")]
    [InlineData("")]
    public void TryParse_OfNonsense_GivesTheReason(string expression)
    {
        var parsed = CronSchedule.TryParse(expression, out var schedule, out var reason);

        (parsed, schedule).Should().Be((false, null));
        reason.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void Next_IsAfterTheGivenInstant()
    {
        var hourly = CronSchedule.Parse("0 * * * *");

        var next = hourly.Next(At("2027-01-01T12:00:00Z"), TimeZoneInfo.Utc);

        next.Should().Be(At("2027-01-01T13:00:00Z"));
    }

    private static DateTimeOffset At(string instant) => DateTimeOffset.Parse(instant, CultureInfo.InvariantCulture);
}
