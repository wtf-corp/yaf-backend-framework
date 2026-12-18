using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Core.Messaging;
using YAF.Domain.ValueObjects;
using YAF.Samples.Conference.Catalog.Application.Sessions;
using YAF.Samples.Conference.Catalog.Domain.Sessions;
using YAF.Samples.Conference.Catalog.Infrastructure.Persistence;
using YAF.Samples.Conference.Contracts.Catalog;
using YAF.Samples.Conference.Contracts.Registrations;
using YAF.Testing;

namespace YAF.Samples.Conference.Catalog.Api.IntegrationTests.Sessions;

// The consumer catalog.seat-reservation of Registrations' ReserveSeatRequestedV1 (16 §1.1, §3; 06 §4; plan 0029, item 18): a request delivered
// as a broker would deliver it reserves a seat and publishes the answer, keyed by the session, with the inbox row in one transaction; a
// refusal is answered with its error code. The consumer runs as the system principal with the registrant as initiator. The rows are read with
// SQL as the runtime role under the tenant's row-level security; each test acts in a tenant of its own on the collection's host.
[Trait("Category", "Docker")]
[Collection<CatalogApiHost>]
public sealed class SeatReservationTests(CatalogApiHost app)
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = app.NewTenant();
    private readonly UserId _registrant = UserId.New();
    private readonly Guid _registration = Guid.NewGuid();

    [Fact]
    public async Task Request_ReservesASeatAndAnswersInOneTransactionAsync()
    {
        var session = await StorePublishedAsync(capacity: 2).ConfigureAwait(true);

        await DeliverAsync(new ReserveSeatRequestedV1(session.Value, _registration)).ConfigureAwait(true);

        (await SeatsAsync(session).ConfigureAwait(true)).Should().Equal(RegistrationId.From(_registration));
        Reserved(session).Should().Equal(new SeatReservedV1(session.Value, _registration));
        (await QueryAsync<string>($"SELECT type || ' ' || partition_key AS \"Value\" FROM yaf_outbox")
            .ConfigureAwait(true)).Should().Equal($"conference.catalog.seat-reserved.v1 {session}");
        (await QueryAsync<string>($"SELECT consumer AS \"Value\" FROM yaf_inbox").ConfigureAwait(true)).Should().Equal("catalog.seat-reservation");
    }

    [Fact]
    public async Task Request_DeliveredTwice_ReservesAndAnswersOnceAsync()
    {
        var session = await StorePublishedAsync(capacity: 2).ConfigureAwait(true);
        await DeliverAsync(new ReserveSeatRequestedV1(session.Value, _registration)).ConfigureAwait(true);
        var first = (await QueryAsync<Guid>($"SELECT message_id AS \"Value\" FROM yaf_inbox").ConfigureAwait(true)).Should().ContainSingle().Subject;

        await app.Messaging.RedeliverAsync(MessageId.From(first), _ct).ConfigureAwait(true);
        await app.Messaging.WaitForIdleAsync(_ct).ConfigureAwait(true);

        (await SeatsAsync(session).ConfigureAwait(true)).Should().ContainSingle();
        Reserved(session).Should().ContainSingle();
        (await QueryAsync<int>($"SELECT count(*)::int AS \"Value\" FROM yaf_outbox").ConfigureAwait(true)).Should().Equal(1);
    }

    [Fact]
    public async Task Request_ForAFullSession_AnswersRejectedWithTheErrorCodeAsync()
    {
        var session = await StorePublishedAsync(capacity: 1).ConfigureAwait(true);
        await DeliverAsync(new ReserveSeatRequestedV1(session.Value, Guid.NewGuid())).ConfigureAwait(true);

        await DeliverAsync(new ReserveSeatRequestedV1(session.Value, _registration)).ConfigureAwait(true);

        (await SeatsAsync(session).ConfigureAwait(true)).Should().NotContain(RegistrationId.From(_registration)).And.HaveCount(1);
        Rejected(session).Should()
            .Equal(new SeatReservationRejectedV1(session.Value, _registration, "catalog.session.seat_limit_exceeded"));
    }

    [Fact]
    public async Task Request_ForAnUnknownSession_AnswersRejectedAsync()
    {
        var unknown = SessionId.New();

        await DeliverAsync(new ReserveSeatRequestedV1(unknown.Value, _registration)).ConfigureAwait(true);

        Rejected(unknown).Should()
            .Equal(new SeatReservationRejectedV1(unknown.Value, _registration, "catalog.session.not_found"));
        app.Messaging.DeadLetters.Should().NotContain(letter => letter.TenantId == _tenant);
    }

    [Fact]
    public async Task Seat_IsStampedWithTheSystemActorAndTheInitiatorAsync()
    {
        var session = await StorePublishedAsync(capacity: 2).ConfigureAwait(true);

        await DeliverAsync(new ReserveSeatRequestedV1(session.Value, _registration)).ConfigureAwait(true);

        (await QueryAsync<Guid>($"SELECT created_by AS \"Value\" FROM seats WHERE registration_id = {_registration}").ConfigureAwait(true))
            .Should().Equal(_registrant.Value);
        (await QueryAsync<string>($"SELECT actor || ' ' || initiator AS \"Value\" FROM yaf_audit WHERE entity = 'Seat.IMemento'")
                .ConfigureAwait(true)).Should().Equal($"system:consumer:catalog.seat-reservation user:{_registrant}");
    }

    private async Task DeliverAsync(ReserveSeatRequestedV1 request)
    {
        await app.Messaging.DeliverAsync(request, _tenant, new PrincipalRef(PrincipalKind.User, _registrant), ct: _ct).ConfigureAwait(true);
        await app.Messaging.WaitForIdleAsync(_ct).ConfigureAwait(true);
    }

    private IReadOnlyList<SeatReservedV1> Reserved(SessionId session) =>
        [.. app.Messaging.Published<SeatReservedV1>().Where(answer => answer.SessionId == session.Value)];

    private IReadOnlyList<SeatReservationRejectedV1> Rejected(SessionId session) =>
        [.. app.Messaging.Published<SeatReservationRejectedV1>().Where(answer => answer.SessionId == session.Value)];

    private async Task<SessionId> StorePublishedAsync(int capacity)
    {
        var price = new Money(49m, Currency.FromCode("EUR").ShouldSucceed());
        var session = Session.Create(SessionId.New(), "Domain modelling", capacity, SessionFormat.Talk, price).ShouldSucceed();
        session.Publish().ShouldSucceed();
        await app.SeedAsync(_tenant, Principal.User(UserId.New()), async services =>
        {
            await services.GetRequiredService<ISessionRepository>().AddAsync(session, _ct).ConfigureAwait(true);
            await services.GetRequiredService<CatalogDbContext>().SaveChangesAsync(_ct).ConfigureAwait(true);
        }).ConfigureAwait(true);
        return session.Id;
    }

    private async Task<IReadOnlyList<RegistrationId>> SeatsAsync(SessionId id)
    {
        IReadOnlyList<RegistrationId> seats = [];
        await app.SeedAsync(_tenant, Principal.User(UserId.New()), async services =>
        {
            var session = await services.GetRequiredService<ISessionRepository>().FindAsync(id, _ct).ConfigureAwait(true);
            seats = [.. session!.Seats.Select(seat => seat.RegistrationId)];
        }).ConfigureAwait(true);
        return seats;
    }

    // The values the query returns, as the test's tenant reads them with SQL under row-level security.
    private async Task<IReadOnlyList<T>> QueryAsync<T>(FormattableString sql)
    {
        IReadOnlyList<T> values = [];
        await app.SeedAsync(_tenant, Principal.User(UserId.New()), async services =>
            values = await services.GetRequiredService<CatalogDbContext>().Database.SqlQuery<T>(sql).ToListAsync(_ct).ConfigureAwait(true))
            .ConfigureAwait(true);
        return values;
    }
}
