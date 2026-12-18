using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Domain.ValueObjects;
using YAF.Samples.Conference.Catalog.Application.Sessions;
using YAF.Samples.Conference.Catalog.Domain.Sessions;
using YAF.Samples.Conference.Catalog.Infrastructure.Persistence;
using YAF.Samples.Conference.Contracts.Catalog;
using YAF.Samples.Conference.Contracts.Registrations;
using YAF.Testing;

namespace YAF.Samples.Conference.Catalog.Api.IntegrationTests;

// Concurrent seat reservations never exceed a session's capacity (16 §3): more requests than seats arrive at once, without a partition key,
// so the host handles them side by side. Two that reserve at the same time meet the session's version: the second fails with
// core.concurrency.conflict, rolls back with its inbox row and is delivered again (plan 0033, risks). The test asserts the end state, not the
// number of attempts: as many seats as the capacity, and exactly one answer for each registration.
[Trait("Category", "Docker")]
[Collection<CatalogApiHost>]
public sealed class SeatLimitConcurrencyTests(CatalogApiHost app)
{
    private const int Capacity = 3;
    private const int Requests = 8;

    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = app.NewTenant();

    [Fact]
    public async Task ConcurrentRequests_NeverExceedTheCapacityAsync()
    {
        var session = await StorePublishedAsync().ConfigureAwait(true);
        Guid[] registrations = [.. Enumerable.Range(0, Requests).Select(_ => Guid.NewGuid())];

        await Task.WhenAll(registrations.Select(registration =>
            app.Messaging.DeliverAsync(new ReserveSeatRequestedV1(session.Value, registration), _tenant, ct: _ct))).ConfigureAwait(true);
        await app.Messaging.WaitForIdleAsync(_ct).ConfigureAwait(true);

        var reserved = app.Messaging.Published<SeatReservedV1>().Where(answer => answer.SessionId == session.Value)
            .Select(answer => answer.RegistrationId).ToList();
        var rejected = app.Messaging.Published<SeatReservationRejectedV1>().Where(answer => answer.SessionId == session.Value).ToList();
        (await SeatsAsync(session).ConfigureAwait(true)).Should().HaveCount(Capacity).And.BeEquivalentTo(reserved.Select(RegistrationId.From));
        reserved.Concat(rejected.Select(answer => answer.RegistrationId)).Should().BeEquivalentTo(registrations);
        rejected.Should().AllSatisfy(answer => answer.Reason.Should().Be("catalog.session.seat_limit_exceeded"));
        app.Messaging.DeadLetters.Should().NotContain(letter => letter.TenantId == _tenant);
    }

    private async Task<SessionId> StorePublishedAsync()
    {
        var price = new Money(49m, Currency.FromCode("EUR").ShouldSucceed());
        var session = Session.Create(SessionId.New(), "Domain modelling", Capacity, SessionFormat.Talk, price).ShouldSucceed();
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
}
