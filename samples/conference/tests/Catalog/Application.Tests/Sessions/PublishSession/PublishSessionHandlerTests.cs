using System.Globalization;
using System.Reflection;
using Microsoft.Extensions.Options;
using YAF.Application.Authorization;
using YAF.Application.BusinessEvents;
using YAF.Application.Jobs;
using YAF.Application.Scheduling;
using YAF.Domain.ValueObjects;
using YAF.Samples.Conference.Catalog.Application.Authorization;
using YAF.Samples.Conference.Catalog.Application.Sessions.PublishSession;
using YAF.Samples.Conference.Catalog.Domain.Sessions;
using YAF.Testing;
// The job's name is also the name of its folder's namespace, and that of this project's tests of it.
using SendSessionReminderJob = YAF.Samples.Conference.Catalog.Application.Sessions.SendSessionReminder.SendSessionReminder;

namespace YAF.Samples.Conference.Catalog.Application.Tests.Sessions.PublishSession;

public sealed class PublishSessionHandlerTests
{
    private readonly ListTracker _tracker = new();
    private readonly InMemorySessionRepository _sessions;
    private readonly RecordingRecorder _events = new();
    private readonly RecordingJobScheduler _jobs = new();
    private readonly TestClock _clock = new();
    private readonly QuietHours _quietHours;

    public PublishSessionHandlerTests()
    {
        _sessions = new InMemorySessionRepository(_tracker);

        // Quiet from 22:00 to 07:00 in Berlin, which is UTC+1 in March 2027.
        _quietHours = new QuietHours(
            Options.Create(new QuietHoursOptions { Start = new TimeOnly(22, 0), End = new TimeOnly(7, 0), TimeZone = "Europe/Berlin" }),
            _clock.TimeProvider);
    }

    [Fact]
    public async Task Publish_KnownSession_SucceedsAsync()
    {
        var session = await StoreDraftAsync();
        var handler = new PublishSessionHandler(_sessions, _events, _jobs, _quietHours, _clock.TimeProvider);

        var result = await handler.HandleAsync(new PublishSessionCommand(session.Id), TestContext.Current.CancellationToken);

        result.ShouldSucceed();
        var stored = await _sessions.FindAsync(session.Id, TestContext.Current.CancellationToken);
        stored!.Status.Should().Be(SessionStatus.Published);
    }

    [Fact]
    public async Task Publish_KnownSession_RecordsSessionPublishedAsync()
    {
        var session = await StoreDraftAsync();
        var handler = new PublishSessionHandler(_sessions, _events, _jobs, _quietHours, _clock.TimeProvider);

        await handler.HandleAsync(new PublishSessionCommand(session.Id), TestContext.Current.CancellationToken);

        _events.Recorded.Should().Equal(new BusinessEvent("session.published", session.Id));
    }

    [Fact]
    public async Task Publish_UnknownSession_IsNotFoundAsync()
    {
        var handler = new PublishSessionHandler(_sessions, _events, _jobs, _quietHours, _clock.TimeProvider);

        var result = await handler.HandleAsync(new PublishSessionCommand(SessionId.New()), TestContext.Current.CancellationToken);

        result.ShouldFailWith(Session.Errors.NotFound);
    }

    [Fact]
    public async Task Publish_PublishedSession_IsAlreadyPublishedAsync()
    {
        var session = await StoreDraftAsync();
        session.Publish().ShouldSucceed();
        var handler = new PublishSessionHandler(_sessions, _events, _jobs, _quietHours, _clock.TimeProvider);

        var result = await handler.HandleAsync(new PublishSessionCommand(session.Id), TestContext.Current.CancellationToken);

        result.ShouldFailWith(Session.Errors.AlreadyPublished);
    }

    [Fact]
    public async Task Publish_PublishedSession_RecordsNothingAsync()
    {
        var session = await StoreDraftAsync();
        session.Publish().ShouldSucceed();
        var handler = new PublishSessionHandler(_sessions, _events, _jobs, _quietHours, _clock.TimeProvider);

        await handler.HandleAsync(new PublishSessionCommand(session.Id), TestContext.Current.CancellationToken);

        _events.Recorded.Should().BeEmpty();
    }

    [Theory]
    [InlineData("2027-03-04T14:00:00Z", "2027-03-03T14:00:00Z")]
    [InlineData("2027-03-04T05:00:00Z", "2027-03-03T06:00:00Z")]
    public async Task Publish_ScheduledSession_SchedulesOneReminderADayBeforeOutsideQuietHoursAsync(string startsAt, string notBefore)
    {
        var session = await StoreDraftAsync(DateTimeOffset.Parse(startsAt, CultureInfo.InvariantCulture));
        var handler = new PublishSessionHandler(_sessions, _events, _jobs, _quietHours, _clock.TimeProvider);

        await handler.HandleAsync(new PublishSessionCommand(session.Id), TestContext.Current.CancellationToken);

        var (job, options) = _jobs.Scheduled().Should().ContainSingle().Subject;
        job.Should().Be(new SendSessionReminderJob(session.Id.Value));
        options.Should().Be(new JobOptions(NotBefore: DateTimeOffset.Parse(notBefore, CultureInfo.InvariantCulture), DeduplicationKey: session.Id.ToString()));
    }

    [Fact]
    public async Task Publish_LessThanADayBeforeInQuietHours_RemindsWhenTheyEndAsync()
    {
        // Published at 23:00 in Berlin for 14:00 the next day: a day before has passed, and now is inside the quiet hours.
        _clock.SetNow(new DateTimeOffset(2027, 3, 3, 22, 0, 0, TimeSpan.Zero));
        var session = await StoreDraftAsync(new DateTimeOffset(2027, 3, 4, 13, 0, 0, TimeSpan.Zero));
        var handler = new PublishSessionHandler(_sessions, _events, _jobs, _quietHours, _clock.TimeProvider);

        await handler.HandleAsync(new PublishSessionCommand(session.Id), TestContext.Current.CancellationToken);

        var (_, options) = _jobs.Scheduled().Should().ContainSingle().Subject;
        options.Should().Be(new JobOptions(NotBefore: new DateTimeOffset(2027, 3, 4, 6, 0, 0, TimeSpan.Zero), DeduplicationKey: session.Id.ToString()));
    }

    [Fact]
    public async Task Publish_LessThanADayBeforeOutsideQuietHours_RemindsNowAsync()
    {
        // Published at 20:00 in Berlin for 14:00 the next day.
        _clock.SetNow(new DateTimeOffset(2027, 3, 3, 19, 0, 0, TimeSpan.Zero));
        var session = await StoreDraftAsync(new DateTimeOffset(2027, 3, 4, 13, 0, 0, TimeSpan.Zero));
        var handler = new PublishSessionHandler(_sessions, _events, _jobs, _quietHours, _clock.TimeProvider);

        await handler.HandleAsync(new PublishSessionCommand(session.Id), TestContext.Current.CancellationToken);

        var (_, options) = _jobs.Scheduled().Should().ContainSingle().Subject;
        options.Should().Be(new JobOptions(NotBefore: _clock.Now, DeduplicationKey: session.Id.ToString()));
    }

    [Fact]
    public async Task Publish_StartingBeforeTheQuietHoursEnd_SchedulesNoReminderAsync()
    {
        // Published at 23:00 in Berlin for 06:00 the next day: the quiet hours end at 07:00, after the start.
        _clock.SetNow(new DateTimeOffset(2027, 3, 3, 22, 0, 0, TimeSpan.Zero));
        var session = await StoreDraftAsync(new DateTimeOffset(2027, 3, 4, 5, 0, 0, TimeSpan.Zero));
        var handler = new PublishSessionHandler(_sessions, _events, _jobs, _quietHours, _clock.TimeProvider);

        await handler.HandleAsync(new PublishSessionCommand(session.Id), TestContext.Current.CancellationToken);

        _jobs.Scheduled().Should().BeEmpty();
    }

    [Fact]
    public async Task Publish_SessionWithoutASchedule_SchedulesNoReminderAsync()
    {
        var session = await StoreDraftAsync();
        var handler = new PublishSessionHandler(_sessions, _events, _jobs, _quietHours, _clock.TimeProvider);

        await handler.HandleAsync(new PublishSessionCommand(session.Id), TestContext.Current.CancellationToken);

        _jobs.Scheduled().Should().BeEmpty();
    }

    [Fact]
    public async Task Publish_PublishedSession_SchedulesNoReminderAsync()
    {
        var session = await StoreDraftAsync(new DateTimeOffset(2027, 3, 4, 14, 0, 0, TimeSpan.Zero));
        session.Publish().ShouldSucceed();
        var handler = new PublishSessionHandler(_sessions, _events, _jobs, _quietHours, _clock.TimeProvider);

        await handler.HandleAsync(new PublishSessionCommand(session.Id), TestContext.Current.CancellationToken);

        _jobs.Scheduled().Should().BeEmpty();
    }

    [Fact]
    public void Command_RequiresThePrivilegedPermission()
    {
        var markers = typeof(PublishSessionCommand).GetCustomAttributes(inherit: false)
            .Where(attribute => attribute is RequiresPermissionAttribute or AllowAnonymousRequestAttribute or SystemOnlyAttribute)
            .ToArray();

        var marker = markers.Should().ContainSingle().Which.Should().BeOfType<RequiresPermissionAttribute>().Subject;
        (marker.Feature, marker.Permission).Should().Be(("sessions", "publish"));
        Capabilities.Sessions[marker.Permission].Privileged.Should().BeTrue();
    }

    private async Task<Session> StoreDraftAsync(DateTimeOffset? startsAt = null)
    {
        var schedule = startsAt is { } start ? Period.Create(start, start.AddHours(1)).ShouldSucceed() : null;
        var session = Session.Create(
                SessionId.New(), "Domain modelling", 30, SessionFormat.Talk, new Money(49.00m, Currency.FromCode("EUR").Value), schedule)
            .ShouldSucceed();
        await _sessions.AddAsync(session, TestContext.Current.CancellationToken).ConfigureAwait(true);
        return session;
    }

    private sealed class RecordingRecorder : IBusinessEventRecorder
    {
        public List<BusinessEvent> Recorded { get; } = [];

        public void Record(BusinessEvent businessEvent) => Recorded.Add(businessEvent);
    }
}
