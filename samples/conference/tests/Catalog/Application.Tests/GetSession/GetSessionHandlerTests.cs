using YAF.Samples.Conference.Catalog.Application.Sessions.GetSession;
using YAF.Samples.Conference.Catalog.Domain.Sessions;
using YAF.Testing;

namespace YAF.Samples.Conference.Catalog.Application.Tests.GetSession;

public sealed class GetSessionHandlerTests
{
    private readonly InMemorySessionReadModel _sessions = new();

    [Fact]
    public async Task Handle_Unknown_FailsWithNotFoundAsync()
    {
        var handler = new GetSessionHandler(_sessions);

        var result = await handler.HandleAsync(new GetSessionQuery(SessionId.New()), TestContext.Current.CancellationToken);

        result.ShouldFailWith(Session.Errors.NotFound);
    }

    [Fact]
    public async Task Handle_Known_ReturnsTheResponseAsync()
    {
        var known = new GetSessionResponse(SessionId.New(), "Domain modelling", 30, "talk", 49.00m, "EUR");
        _sessions.Add(known);
        var handler = new GetSessionHandler(_sessions);

        var response = (await handler.HandleAsync(new GetSessionQuery(known.Id), TestContext.Current.CancellationToken)).ShouldSucceed();

        response.Should().Be(known);
    }
}
