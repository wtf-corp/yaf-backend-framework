using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Domain.ValueObjects;
using YAF.Samples.Conference.Catalog.Application.Sessions;
using YAF.Samples.Conference.Catalog.Domain.Sessions;
using YAF.Samples.Conference.Catalog.Infrastructure.Persistence;
using YAF.Testing;

namespace YAF.Samples.Conference.Catalog.Api.IntegrationTests.Persistence;

// The repository stores a session in the database the catalog's migrator set up (05 §9), as the runtime role under the tenant's row-level
// security, and a new scope reads it back. The test saves the context as the unit of work does; the repository never saves.
[Trait("Category", "Docker")]
[Collection<CatalogApiHost>]
public sealed class SessionRepositoryTests(CatalogApiHost app)
{
    private static readonly DateTimeOffset s_start = new(2027, 3, 4, 9, 0, 0, TimeSpan.Zero);
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = TenantId.New();
    private readonly Principal _organiser = Principal.User(UserId.New());

    #region repository-test
    [Fact]
    public async Task Add_ThenFind_RestoresTheSessionAsync()
    {
        var price = new Money(120m, Currency.FromCode("EUR").ShouldSucceed());
        var schedule = Period.Create(s_start, s_start.AddHours(3)).ShouldSucceed();
        var session = Session.Create(SessionId.New(), "Event storming", 12, SessionFormat.Workshop, price, schedule).ShouldSucceed();
        await app.SeedAsync(_tenant, _organiser, async services =>
        {
            await services.GetRequiredService<ISessionRepository>().AddAsync(session, _ct).ConfigureAwait(true);
            await services.GetRequiredService<CatalogDbContext>().SaveChangesAsync(_ct).ConfigureAwait(true);
        }).ConfigureAwait(true);
        Session? found = null;

        await app.SeedAsync(_tenant, _organiser, async services =>
            found = await services.GetRequiredService<ISessionRepository>().FindAsync(session.Id, _ct).ConfigureAwait(true)).ConfigureAwait(true);

        found.Should().BeEquivalentTo(new { session.Id, session.Title, session.Capacity, session.Status, session.Format, session.Price, session.Schedule });
    }
    #endregion

    // The speakers' clear members come back; the repository protects the encrypted ones (plan 0023, T28), which T63 proves. Adding a
    // speaker creates its subject key, which needs a transaction, so the seed runs in one, as the unit of work does.
    [Fact]
    public async Task Add_ThenFind_RestoresTheSpeakersAsync()
    {
        var email = EmailAddress.Create("speaker-0001@example.test").ShouldSucceed();
        var price = new Money(49m, Currency.FromCode("EUR").ShouldSucceed());
        var session = Session.Create(SessionId.New(), "Domain modelling", 30, SessionFormat.Talk, price).ShouldSucceed();
        session.AddSpeaker(SpeakerId.New(), email, "Given-0001", "Family-0001").ShouldSucceed();
        await app.SeedAsync(_tenant, _organiser, async services =>
        {
            var db = services.GetRequiredService<CatalogDbContext>();
            await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                var transaction = await db.Database.BeginTransactionAsync(_ct).ConfigureAwait(true);
                await using var disposeTransaction = transaction.ConfigureAwait(true);
                await services.GetRequiredService<ISessionRepository>().AddAsync(session, _ct).ConfigureAwait(true);
                await db.SaveChangesAsync(_ct).ConfigureAwait(true);
                await transaction.CommitAsync(_ct).ConfigureAwait(true);
            }).ConfigureAwait(true);
        }).ConfigureAwait(true);
        Session? found = null;

        await app.SeedAsync(_tenant, _organiser, async services =>
            found = await services.GetRequiredService<ISessionRepository>().FindAsync(session.Id, _ct).ConfigureAwait(true)).ConfigureAwait(true);

        found!.Speakers.Should().ContainSingle().Which.Should().BeEquivalentTo(new { session.Speakers[0].Id, session.Speakers[0].FamilyName });
    }
}
