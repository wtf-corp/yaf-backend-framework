using YAF.Application.Jobs;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Domain.ValueObjects;
using YAF.Samples.Conference.Catalog.Application.Sessions.CloseFinishedSessions;
using YAF.Samples.Conference.Catalog.Domain.Sessions;
using YAF.Testing;

namespace YAF.Samples.Conference.Catalog.Application.Tests.Sessions.CloseFinishedSessions;

public sealed class CloseFinishedSessionsOfTenantHandlerTests
{
    private static readonly Money s_price = new(0m, Currency.FromCode("EUR").Value);
    private readonly TestClock _clock = new();
    private readonly InMemorySessionRepository _sessions = new(new ListTracker());
    private readonly JobContext _context = new(JobId.New(), "catalog.close-finished-sessions-of-tenant", "default", 1);

    [Fact]
    public async Task Handle_ClosesTheFinishedSessionsOnlyAsync()
    {
        var finished = await StoreAsync(endsIn: TimeSpan.Zero);
        var running = await StoreAsync(endsIn: TimeSpan.FromMinutes(1));
        var unscheduled = await StoreAsync(endsIn: null);
        var draft = await StoreAsync(endsIn: TimeSpan.FromHours(-1), publish: false);

        var result = await HandleAsync();

        result.ShouldSucceed();
        (finished.Status, running.Status, unscheduled.Status, draft.Status).Should().Be(
            (SessionStatus.Closed, SessionStatus.Published, SessionStatus.Published, SessionStatus.Draft));
    }

    [Fact]
    public async Task Handle_Twice_SucceedsAndLeavesTheSessionClosedAsync()
    {
        var finished = await StoreAsync(endsIn: TimeSpan.FromHours(-1));
        await HandleAsync();

        var result = await HandleAsync();

        result.ShouldSucceed();
        finished.Status.Should().Be(SessionStatus.Closed);
    }

    [Fact]
    public async Task Handle_MoreThanItsLimit_ClosesAsManyAsItsLimitAsync()
    {
        var sessions = await Task.WhenAll(Enumerable.Range(0, CloseFinishedSessionsOfTenantHandler.Limit + 1)
            .Select(_ => StoreAsync(endsIn: TimeSpan.FromHours(-1))));

        await HandleAsync();

        sessions.Count(session => session.Status == SessionStatus.Closed).Should().Be(CloseFinishedSessionsOfTenantHandler.Limit);
        sessions.Should().ContainSingle(session => session.Status == SessionStatus.Published);
    }

    private ValueTask<Result> HandleAsync() =>
        new CloseFinishedSessionsOfTenantHandler(_sessions, _clock.TimeProvider)
            .HandleAsync(new CloseFinishedSessionsOfTenant(), _context, TestContext.Current.CancellationToken);

    // A published session, or a draft, that ends endsIn from the clock's time, an hour after it starts; or one without a schedule.
    private async Task<Session> StoreAsync(TimeSpan? endsIn, bool publish = true)
    {
        var schedule = endsIn is { } offset ? Period.Create(_clock.Now + offset - TimeSpan.FromHours(1), _clock.Now + offset).ShouldSucceed() : null;
        var session = Session.Create(SessionId.New(), "Closing", 30, SessionFormat.Talk, s_price, schedule).ShouldSucceed();
        if (publish)
        {
            session.Publish().ShouldSucceed();
        }

        await _sessions.AddAsync(session, TestContext.Current.CancellationToken).ConfigureAwait(true);
        return session;
    }
}
