using YAF.Application.Jobs;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Domain.ValueObjects;
using YAF.Samples.Conference.Catalog.Application.Sessions.SendSessionReminder;
using YAF.Samples.Conference.Catalog.Domain.Sessions;
using YAF.Testing;
// The job's name is also the name of its folder's namespace, and that of these tests.
using SendSessionReminderJob = YAF.Samples.Conference.Catalog.Application.Sessions.SendSessionReminder.SendSessionReminder;

namespace YAF.Samples.Conference.Catalog.Application.Tests.Sessions.SendSessionReminder;

public sealed class SendSessionReminderHandlerTests
{
    private readonly InMemorySessionRepository _sessions = new(new ListTracker());
    private readonly RecordingReminders _reminders = new();
    private readonly JobContext _context = new(JobId.New(), "catalog.send-session-reminder", "default", 1);

    [Fact]
    public async Task Handle_PublishedSession_RemindsWithTheJobIdAsIdempotencyKeyAsync()
    {
        var session = await StoreAsync(publish: true, cancel: false);

        var result = await HandleAsync(session.Id);

        result.ShouldSucceed();
        _reminders.Reminded.Should().Equal((session.Id, _context.JobId.ToString()));
    }

    [Fact]
    public async Task Handle_CancelledSession_RemindsNobodyAsync()
    {
        var session = await StoreAsync(publish: true, cancel: true);

        var result = await HandleAsync(session.Id);

        result.ShouldSucceed();
        _reminders.Reminded.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_UnknownSession_RemindsNobodyAsync()
    {
        var result = await HandleAsync(SessionId.New());

        result.ShouldSucceed();
        _reminders.Reminded.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_FailedReminder_FailsTheJobAsync()
    {
        var session = await StoreAsync(publish: true, cancel: false);
        _reminders.Failure = Session.Errors.NotFound;

        var result = await HandleAsync(session.Id);

        result.ShouldFailWith(Session.Errors.NotFound);
    }

    private ValueTask<Result> HandleAsync(SessionId session) =>
        new SendSessionReminderHandler(_sessions, _reminders)
            .HandleAsync(new SendSessionReminderJob(session.Value), _context, TestContext.Current.CancellationToken);

    private async Task<Session> StoreAsync(bool publish, bool cancel)
    {
        var start = new DateTimeOffset(2027, 3, 4, 14, 0, 0, TimeSpan.Zero);
        var session = Session.Create(
                SessionId.New(), "Domain modelling", 30, SessionFormat.Talk, new Money(49.00m, Currency.FromCode("EUR").Value),
                Period.Create(start, start.AddHours(1)).ShouldSucceed())
            .ShouldSucceed();
        if (publish)
        {
            session.Publish().ShouldSucceed();
        }

        if (cancel)
        {
            session.Cancel().ShouldSucceed();
        }

        await _sessions.AddAsync(session, TestContext.Current.CancellationToken).ConfigureAwait(true);
        return session;
    }

    // The port of the handler tests: records each reminder, or fails with the error it is given.
    private sealed class RecordingReminders : ISessionReminders
    {
        public List<(SessionId SessionId, string IdempotencyKey)> Reminded { get; } = [];

        public ErrorDescriptor? Failure { get; set; }

        public ValueTask<Result> RemindAsync(SessionId sessionId, string idempotencyKey, CancellationToken ct)
        {
            if (Failure is { } failure)
            {
                return ValueTask.FromResult<Result>(failure);
            }

            Reminded.Add((sessionId, idempotencyKey));
            return ValueTask.FromResult(Result.Success());
        }
    }
}
