using YAF.Samples.Conference.Catalog.Application.Sessions.CreateSession;
using YAF.Samples.Conference.Catalog.Domain.Sessions;
using YAF.Testing;

namespace YAF.Samples.Conference.Catalog.Application.Tests.Sessions.CreateSession;

public sealed class CreateSessionHandlerTests
{
    private readonly ListTracker _tracker = new();
    private readonly InMemorySessionRepository _sessions;

    public CreateSessionHandlerTests() => _sessions = new InMemorySessionRepository(_tracker);

    [Fact]
    public async Task Handle_Valid_StoresTheSession()
    {
        var handler = new CreateSessionHandler(_sessions);
        var command = new CreateSessionCommand(new CreateSessionCommand.Input("Domain modelling", 30, "talk", 49.00m, "EUR"));

        var response = (await handler.HandleAsync(command, TestContext.Current.CancellationToken)).ShouldSucceed();

        var stored = _sessions.Stored.Should().ContainSingle().Subject;
        stored.Id.Should().Be(response.Id);
        stored.Title.Should().Be("Domain modelling");
        stored.Capacity.Should().Be(30);
        stored.Format.Should().Be(SessionFormat.Talk);
        stored.Price.Amount.Should().Be(49.00m);
        stored.Price.Currency.Code.Should().Be("EUR");
        stored.Schedule.Should().BeNull();
    }
}
