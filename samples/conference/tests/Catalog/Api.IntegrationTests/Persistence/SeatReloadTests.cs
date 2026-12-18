using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Domain.ValueObjects;
using YAF.Samples.Conference.Catalog.Application.Sessions;
using YAF.Samples.Conference.Catalog.Domain.Sessions;
using YAF.Samples.Conference.Catalog.Infrastructure.Persistence;
using YAF.Testing;

namespace YAF.Samples.Conference.Catalog.Api.IntegrationTests.Persistence;

// A session's seats survive a reload (16 §3; 05 §3): the repository restores a session with its seats, matched by id, and a seat reserved on
// a stored session gives the session a new version, though only a child row changed. Each scope saves the context as the unit of work does;
// the repository never saves. The test acts in a tenant of its own on the collection's host.
[Trait("Category", "Docker")]
[Collection<CatalogApiHost>]
public sealed class SeatReloadTests(CatalogApiHost app)
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = TenantId.New();
    private readonly Principal _organiser = Principal.User(UserId.New());

    [Fact]
    public async Task ReservedSeat_IsStoredAndRestoredAsync()
    {
        var session = Published();
        session.ReserveSeat(RegistrationId.New()).ShouldSucceed();
        await AddAsync(session).ConfigureAwait(true);

        var found = await FindAsync(session.Id).ConfigureAwait(true);

        found!.Seats.Should().ContainSingle().Which.Should().BeEquivalentTo(new { session.Seats[0].Id, session.Seats[0].RegistrationId });
    }

    [Fact]
    public async Task ReserveSeat_RaisesTheVersionAsync()
    {
        var session = Published();
        await AddAsync(session).ConfigureAwait(true);
        var before = (await FindAsync(session.Id).ConfigureAwait(true))!.Version;

        await app.SeedAsync(_tenant, _organiser, async services =>
        {
            var sessions = services.GetRequiredService<ISessionRepository>();
            var stored = (await sessions.FindAsync(session.Id, _ct).ConfigureAwait(true))!;
            stored.ReserveSeat(RegistrationId.New()).ShouldSucceed();
            await sessions.UpdateAsync(stored, _ct).ConfigureAwait(true);
            await services.GetRequiredService<CatalogDbContext>().SaveChangesAsync(_ct).ConfigureAwait(true);
        }).ConfigureAwait(true);

        var after = await FindAsync(session.Id).ConfigureAwait(true);
        after!.Seats.Should().ContainSingle();
        after.Version.Should().NotBe(before);
    }

    private static Session Published()
    {
        var price = new Money(49m, Currency.FromCode("EUR").ShouldSucceed());
        var session = Session.Create(SessionId.New(), "Domain modelling", 30, SessionFormat.Talk, price).ShouldSucceed();
        session.Publish().ShouldSucceed();
        return session;
    }

    private Task AddAsync(Session session) =>
        app.SeedAsync(_tenant, _organiser, async services =>
        {
            await services.GetRequiredService<ISessionRepository>().AddAsync(session, _ct).ConfigureAwait(true);
            await services.GetRequiredService<CatalogDbContext>().SaveChangesAsync(_ct).ConfigureAwait(true);
        });

    private async Task<Session?> FindAsync(SessionId id)
    {
        Session? found = null;
        await app.SeedAsync(_tenant, _organiser, async services =>
            found = await services.GetRequiredService<ISessionRepository>().FindAsync(id, _ct).ConfigureAwait(true)).ConfigureAwait(true);
        return found;
    }
}
