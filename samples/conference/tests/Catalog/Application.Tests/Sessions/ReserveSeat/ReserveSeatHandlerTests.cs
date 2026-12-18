using YAF.Application.Authorization;
using YAF.Core.Results;
using YAF.Domain.ValueObjects;
using YAF.Samples.Conference.Catalog.Application.Sessions.ReserveSeat;
using YAF.Samples.Conference.Catalog.Domain.Sessions;
using YAF.Samples.Conference.Contracts.Catalog;
using YAF.Testing;

namespace YAF.Samples.Conference.Catalog.Application.Tests.Sessions.ReserveSeat;

public sealed class ReserveSeatHandlerTests
{
    private readonly InMemorySessionRepository _sessions = new(new ListTracker());
    private readonly RecordingIntegrationEventPublisher _publisher = new();
    private readonly RegistrationId _registration = RegistrationId.New();

    [Fact]
    public async Task Handle_OpenSession_ReservesASeatAsync()
    {
        var session = await StoreAsync(capacity: 1, published: true);

        var result = await HandleAsync(session.Id);

        result.ShouldSucceed();
        var stored = await _sessions.FindAsync(session.Id, TestContext.Current.CancellationToken);
        stored!.Seats.Should().ContainSingle().Which.RegistrationId.Should().Be(_registration);
    }

    [Fact]
    public async Task Handle_OpenSession_PublishesSeatReservedKeyedBySessionAsync()
    {
        var session = await StoreAsync(capacity: 1, published: true);

        await HandleAsync(session.Id);

        var published = _publisher.Published().Should().ContainSingle().Subject;
        published.Event.Should().Be(new SeatReservedV1(session.Id.Value, _registration.Value));
        published.Options!.PartitionKey.Should().Be(session.Id.ToString());
    }

    [Fact]
    public async Task Handle_FullSession_PublishesRejectedWithTheErrorCodeAsync()
    {
        var session = await StoreAsync(capacity: 1, published: true);
        session.ReserveSeat(RegistrationId.New()).ShouldSucceed();

        var result = await HandleAsync(session.Id);

        result.ShouldSucceed();
        var published = _publisher.Published().Should().ContainSingle().Subject;
        published.Event.Should().Be(new SeatReservationRejectedV1(session.Id.Value, _registration.Value, Session.Errors.SeatLimitExceeded.Code));
        published.Options!.PartitionKey.Should().Be(session.Id.ToString());
    }

    [Fact]
    public async Task Handle_DraftSession_PublishesRejectedAsNotOpenAsync()
    {
        var session = await StoreAsync(capacity: 1, published: false);

        await HandleAsync(session.Id);

        _publisher.Published<SeatReservationRejectedV1>().Should().ContainSingle().Which.Reason.Should().Be(Session.Errors.NotOpen.Code);
        session.Seats.Should().BeEmpty();
    }

    [Fact]
    public async Task Handle_UnknownSession_PublishesRejectedAsNotFoundAsync()
    {
        var unknown = SessionId.New();

        var result = await HandleAsync(unknown);

        result.ShouldSucceed();
        _publisher.Published().Should().ContainSingle().Which.Event.Should()
            .Be(new SeatReservationRejectedV1(unknown.Value, _registration.Value, Session.Errors.NotFound.Code));
    }

    [Fact]
    public void Command_IsSystemOnly()
    {
        var markers = typeof(ReserveSeatCommand).GetCustomAttributes(inherit: false)
            .Where(attribute => attribute is RequiresPermissionAttribute or AllowAnonymousRequestAttribute or SystemOnlyAttribute);

        markers.Should().ContainSingle().Which.Should().BeOfType<SystemOnlyAttribute>();
    }

    private ValueTask<Result> HandleAsync(SessionId session) =>
        new ReserveSeatHandler(_sessions, _publisher)
            .HandleAsync(new ReserveSeatCommand(session, _registration), TestContext.Current.CancellationToken);

    private async Task<Session> StoreAsync(int capacity, bool published)
    {
        var price = new Money(49.00m, Currency.FromCode("EUR").Value);
        var session = Session.Create(SessionId.New(), "Domain modelling", capacity, SessionFormat.Talk, price).ShouldSucceed();
        if (published)
        {
            session.Publish().ShouldSucceed();
        }

        await _sessions.AddAsync(session, TestContext.Current.CancellationToken).ConfigureAwait(true);
        return session;
    }
}
