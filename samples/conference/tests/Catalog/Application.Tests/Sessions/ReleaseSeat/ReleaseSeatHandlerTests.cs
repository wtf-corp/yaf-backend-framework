using YAF.Application.Authorization;
using YAF.Core.Results;
using YAF.Domain.ValueObjects;
using YAF.Samples.Conference.Catalog.Application.Sessions.ReleaseSeat;
using YAF.Samples.Conference.Catalog.Domain.Sessions;
using YAF.Testing;

namespace YAF.Samples.Conference.Catalog.Application.Tests.Sessions.ReleaseSeat;

public sealed class ReleaseSeatHandlerTests
{
    private readonly InMemorySessionRepository _sessions = new(new ListTracker());
    private readonly RegistrationId _registration = RegistrationId.New();

    [Fact]
    public async Task Handle_SeatOfTheRegistration_ReleasesItAsync()
    {
        var session = await StoreAsync();
        session.ReserveSeat(_registration).ShouldSucceed();

        var result = await HandleAsync(session.Id);

        result.ShouldSucceed();
        var stored = await _sessions.FindAsync(session.Id, TestContext.Current.CancellationToken);
        stored!.Seats.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_RegistrationWithoutASeat_SucceedsAsync()
    {
        var session = await StoreAsync();
        session.ReserveSeat(RegistrationId.New()).ShouldSucceed();

        var result = await HandleAsync(session.Id);

        result.ShouldSucceed();
        session.Seats.Should().ContainSingle();
    }

    [Fact]
    public async Task Handle_UnknownSession_SucceedsAsync()
    {
        var result = await HandleAsync(SessionId.New());

        result.ShouldSucceed();
    }

    [Fact]
    public void Command_IsSystemOnly()
    {
        var markers = typeof(ReleaseSeatCommand).GetCustomAttributes(inherit: false)
            .Where(attribute => attribute is RequiresPermissionAttribute or AllowAnonymousRequestAttribute or SystemOnlyAttribute);

        markers.Should().ContainSingle().Which.Should().BeOfType<SystemOnlyAttribute>();
    }

    private ValueTask<Result> HandleAsync(SessionId session) =>
        new ReleaseSeatHandler(_sessions).HandleAsync(new ReleaseSeatCommand(session, _registration), TestContext.Current.CancellationToken);

    private async Task<Session> StoreAsync()
    {
        var price = new Money(49.00m, Currency.FromCode("EUR").Value);
        var session = Session.Create(SessionId.New(), "Domain modelling", 30, SessionFormat.Talk, price).ShouldSucceed();
        session.Publish().ShouldSucceed();
        await _sessions.AddAsync(session, TestContext.Current.CancellationToken).ConfigureAwait(true);
        return session;
    }
}
