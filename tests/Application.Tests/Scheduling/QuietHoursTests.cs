using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using YAF.Application;
using YAF.Application.Scheduling;
using YAF.Testing;

namespace Application.Tests.Scheduling;

// 07 §2; 10 §2 (row QuietHours); plan 0032, T14. Berlin is UTC+1 in winter and UTC+2 in summer; on 2027-03-28 its clocks go from 02:00 to
// 03:00.
public sealed class QuietHoursTests
{
    private const string Zone = "Europe/Berlin";
    private const string UnknownZone = "Mars/Olympus_Mons";

    [Fact]
    public void NotBefore_InsideTheWindow_IsItsEnd()
    {
        var clock = new TestClock(Utc(2027, 1, 15, 8, 30));

        var notBefore = QuietHours(new TimeOnly(8, 0), new TimeOnly(12, 0), clock).NotBefore();

        notBefore.Should().Be(Utc(2027, 1, 15, 11, 0));
    }

    [Fact]
    public void OutsideTheWindow_IsUnchanged()
    {
        var quietHours = QuietHours(new TimeOnly(8, 0), new TimeOnly(12, 0), new TestClock());

        quietHours.NotBefore(Utc(2027, 1, 15, 12, 0)).Should().Be(Utc(2027, 1, 15, 12, 0));
        quietHours.NotBefore(Utc(2027, 1, 15, 6, 59)).Should().Be(Utc(2027, 1, 15, 6, 59));
    }

    [Fact]
    public void WindowOverMidnight_IsHonoured()
    {
        var quietHours = QuietHours(new TimeOnly(22, 0), new TimeOnly(7, 0), new TestClock());

        quietHours.NotBefore(Utc(2027, 1, 15, 22, 30)).Should().Be(Utc(2027, 1, 16, 6, 0));
        quietHours.NotBefore(Utc(2027, 1, 16, 4, 0)).Should().Be(Utc(2027, 1, 16, 6, 0));
        quietHours.NotBefore(Utc(2027, 1, 16, 12, 0)).Should().Be(Utc(2027, 1, 16, 12, 0));
    }

    [Fact]
    public void EndInTheHourADaylightSavingChangeSkips_IsTheNextValidInstant()
    {
        var quietHours = QuietHours(new TimeOnly(22, 0), new TimeOnly(2, 30), new TestClock());

        // 01:00 local, inside the window; 02:30 does not exist that night, and 03:00 summer time is the first instant after it.
        quietHours.NotBefore(Utc(2027, 3, 28, 0, 0)).Should().Be(Utc(2027, 3, 28, 1, 0));
    }

    [Fact]
    public void MissingTimeZone_FailsValidation()
    {
        var result = Validate(new QuietHoursOptions { Start = new TimeOnly(22, 0), End = new TimeOnly(7, 0) });

        result.Failures.Should().ContainSingle().Which.Should().Contain("QuietHours:TimeZone");
    }

    [Fact]
    public void UnknownTimeZone_FailsValidation()
    {
        var result = Validate(new QuietHoursOptions { Start = new TimeOnly(22, 0), End = new TimeOnly(7, 0), TimeZone = UnknownZone });

        result.Failures.Should().ContainSingle().Which.Should().Contain("QuietHours:TimeZone").And.NotContain(UnknownZone);
        Validate(new QuietHoursOptions { Start = new TimeOnly(22, 0), End = new TimeOnly(7, 0), TimeZone = Zone }).Succeeded.Should().BeTrue();
    }

    [Fact]
    public void MissingStartOrEnd_FailsValidation()
    {
        var result = Validate(new QuietHoursOptions { TimeZone = Zone });

        result.Failures.Should().HaveCount(2).And.Contain(failure => failure.Contains("QuietHours:Start", StringComparison.Ordinal))
            .And.Contain(failure => failure.Contains("QuietHours:End", StringComparison.Ordinal));
    }

    [Fact]
    public void AddQuietHours_BindsTheSectionAndRegistersASingletonOverTheTimeProvider()
    {
        var clock = new TestClock(Utc(2027, 1, 15, 22, 30));
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["QuietHours:Start"] = "22:00",
            ["QuietHours:End"] = "07:00",
            ["QuietHours:TimeZone"] = Zone,
        }).Build());
        services.AddSingleton(clock.TimeProvider);
        services.AddYafApplication(app => app.AddQuietHours().AddQuietHours());
        using var provider = services.BuildServiceProvider();

        var quietHours = provider.GetRequiredService<QuietHours>();

        quietHours.Should().BeSameAs(provider.GetRequiredService<QuietHours>());
        quietHours.NotBefore().Should().Be(Utc(2027, 1, 16, 6, 0));
    }

    private static QuietHours QuietHours(TimeOnly start, TimeOnly end, TestClock clock) =>
        new(Options.Create(new QuietHoursOptions { Start = start, End = end, TimeZone = Zone }), clock.TimeProvider);

    private static ValidateOptionsResult Validate(QuietHoursOptions options) =>
        new QuietHoursOptionsValidator().Validate(Options.DefaultName, options);

    private static DateTimeOffset Utc(int year, int month, int day, int hour, int minute) =>
        new(year, month, day, hour, minute, 0, TimeSpan.Zero);
}
