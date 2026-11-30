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
    public async Task Handle_Valid_StoresTheSessionAsync()
    {
        var handler = new CreateSessionHandler(_sessions);
        var command = new CreateSessionCommand("Domain modelling", 30, "talk", 49.00m, "EUR");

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

    [Fact]
    public async Task Handle_BlankTitle_FailsAndStoresNothingAsync()
    {
        var handler = new CreateSessionHandler(_sessions);
        var command = new CreateSessionCommand(" ", 30, "talk", 49.00m, "EUR");

        var result = await handler.HandleAsync(command, TestContext.Current.CancellationToken);

        result.ShouldFailWith(Session.Errors.TitleRequired);
        _sessions.Stored.Should().BeEmpty();
    }
}
