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

// The consumer catalog.seat-release of Registrations' ReleaseSeatRequestedV1, the compensation of a registration that timed out (16 §1.1, §3):
// a request delivered as a broker would deliver it frees the seat of the registration, so the next registration can take it; a release of a
// seat that is not there succeeds, and a request delivered again changes nothing. The consumer runs as the system principal with the user who
// caused the release as initiator. Each test acts in a tenant of its own on the collection's host.
[Trait("Category", "Docker")]
[Collection<CatalogApiHost>]
public sealed class SeatReleaseTests(CatalogApiHost app)
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = app.NewTenant();
    private readonly UserId _registrant = UserId.New();
    private readonly Guid _registration = Guid.NewGuid();

    [Fact]
    public async Task Request_FreesTheSeatOfTheRegistrationAsync()
    {
        var session = await StorePublishedAsync(capacity: 1).ConfigureAwait(true);
        await DeliverAsync(new ReserveSeatRequestedV1(session.Value, _registration)).ConfigureAwait(true);
        var reserved = (await FindAsync(session).ConfigureAwait(true)).Version;

        await DeliverAsync(new ReleaseSeatRequestedV1(session.Value, _registration)).ConfigureAwait(true);

        var released = await FindAsync(session).ConfigureAwait(true);
        released.Seats.Should().BeEmpty();
        released.Version.Should().NotBe(reserved);
        var next = Guid.NewGuid();
        await DeliverAsync(new ReserveSeatRequestedV1(session.Value, next)).ConfigureAwait(true);
        app.Messaging.Published<SeatReservedV1>().Where(answer => answer.SessionId == session.Value).Should()
            .Equal(new SeatReservedV1(session.Value, _registration), new SeatReservedV1(session.Value, next));
    }

    [Fact]
    public async Task Request_ForARegistrationWithoutASeat_SucceedsAsync()
    {
        var session = await StorePublishedAsync(capacity: 2).ConfigureAwait(true);
        await DeliverAsync(new ReserveSeatRequestedV1(session.Value, Guid.NewGuid())).ConfigureAwait(true);
        var before = await FindAsync(session).ConfigureAwait(true);

        await DeliverAsync(new ReleaseSeatRequestedV1(session.Value, _registration)).ConfigureAwait(true);

        var after = await FindAsync(session).ConfigureAwait(true);
        after.Seats.Should().ContainSingle();
        after.Version.Should().Be(before.Version);
        (await QueryAsync<string>($"SELECT consumer AS \"Value\" FROM yaf_inbox WHERE consumer = 'catalog.seat-release'").ConfigureAwait(true))
            .Should().ContainSingle();
        app.Messaging.DeadLetters.Should().NotContain(letter => letter.TenantId == _tenant);
    }

    [Fact]
    public async Task Request_DeliveredTwice_ChangesNothingMoreAsync()
    {
        var session = await StorePublishedAsync(capacity: 2).ConfigureAwait(true);
        await DeliverAsync(new ReserveSeatRequestedV1(session.Value, _registration)).ConfigureAwait(true);
        await DeliverAsync(new ReleaseSeatRequestedV1(session.Value, _registration)).ConfigureAwait(true);
        var before = await FindAsync(session).ConfigureAwait(true);
        var release = (await QueryAsync<Guid>($"SELECT message_id AS \"Value\" FROM yaf_inbox WHERE consumer = 'catalog.seat-release'")
            .ConfigureAwait(true)).Should().ContainSingle().Subject;

        await app.Messaging.RedeliverAsync(MessageId.From(release), _ct).ConfigureAwait(true);
        await app.Messaging.WaitForIdleAsync(_ct).ConfigureAwait(true);

        var after = await FindAsync(session).ConfigureAwait(true);
        after.Seats.Should().BeEmpty();
        after.Version.Should().Be(before.Version);
        (await QueryAsync<int>($"SELECT count(*)::int AS \"Value\" FROM yaf_inbox WHERE consumer = 'catalog.seat-release'")
            .ConfigureAwait(true)).Should().Equal(1);
    }

    [Fact]
    public async Task Release_IsStampedWithTheSystemActorAndTheInitiatorAsync()
    {
        var session = await StorePublishedAsync(capacity: 1).ConfigureAwait(true);
        await DeliverAsync(new ReserveSeatRequestedV1(session.Value, _registration)).ConfigureAwait(true);

        await DeliverAsync(new ReleaseSeatRequestedV1(session.Value, _registration)).ConfigureAwait(true);

        (await QueryAsync<Guid>($"SELECT modified_by AS \"Value\" FROM sessions WHERE id = {session.Value}").ConfigureAwait(true))
            .Should().Equal(_registrant.Value);
        (await QueryAsync<string>($"SELECT actor || ' ' || initiator AS \"Value\" FROM yaf_audit WHERE entity = 'Seat.IMemento' AND operation = 'delete'")
                .ConfigureAwait(true)).Should().Equal($"system:consumer:catalog.seat-release user:{_registrant}");
    }

    private async Task DeliverAsync<TEvent>(TEvent request)
        where TEvent : IIntegrationEvent
    {
        await app.Messaging.DeliverAsync(request, _tenant, new PrincipalRef(PrincipalKind.User, _registrant), ct: _ct).ConfigureAwait(true);
        await app.Messaging.WaitForIdleAsync(_ct).ConfigureAwait(true);
    }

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

    private async Task<Session> FindAsync(SessionId id)
    {
        Session? found = null;
        await app.SeedAsync(_tenant, Principal.User(UserId.New()), async services =>
            found = await services.GetRequiredService<ISessionRepository>().FindAsync(id, _ct).ConfigureAwait(true)).ConfigureAwait(true);
        return found!;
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
