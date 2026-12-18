using YAF.Samples.Conference.Registrations.Application.Sessions;
using YAF.Samples.Conference.Registrations.Application.Sessions.RefreshSessionSummary;
using YAF.Samples.Conference.Registrations.Domain.Registrations;
using YAF.Testing;

namespace YAF.Samples.Conference.Registrations.Application.Tests.Sessions;

public sealed class RefreshSessionSummaryHandlerTests
{
    private readonly InMemorySessionSummaries _summaries = new();

    [Fact]
    public async Task Handle_UpsertsBySessionIdAsync()
    {
        var handler = new RefreshSessionSummaryHandler(_summaries);
        var first = new SessionSummary(SessionId.New(), "Domain modelling", null, 30);
        var other = new SessionSummary(SessionId.New(), "Event storming", null, 24);
        var changed = first with { Title = "Domain modelling, hands on" };

        (await handler.HandleAsync(new(first), TestContext.Current.CancellationToken)).ShouldSucceed();
        (await handler.HandleAsync(new(other), TestContext.Current.CancellationToken)).ShouldSucceed();
        (await handler.HandleAsync(new(changed), TestContext.Current.CancellationToken)).ShouldSucceed();

        _summaries.Stored.Values.Should().BeEquivalentTo([changed, other]);
    }

    private sealed class InMemorySessionSummaries : ISessionSummaries
    {
        public Dictionary<SessionId, SessionSummary> Stored { get; } = [];

        public ValueTask UpsertAsync(SessionSummary summary, CancellationToken ct)
        {
            Stored[summary.SessionId] = summary;
            return ValueTask.CompletedTask;
        }
    }
}
