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

// A speaker is the data subject of its personal members (16 §3; 05 §6): the repository encrypts the email and the given name with the
// speaker's key and keeps the email's lookup hash, while the family name, stored in clear for the sorted speaker list, stays readable. The
// stored text is read with SQL, as the runtime role under the tenant's row-level security. A seed that adds a speaker runs in a transaction,
// as the unit of work does, because it creates the speaker's subject key.
[Trait("Category", "Docker")]
[Collection<CatalogApiHost>]
public sealed class SpeakerProtectionTests(CatalogApiHost app)
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = TenantId.New();
    private readonly Principal _organiser = Principal.User(UserId.New());

    [Fact]
    public async Task SavedSpeaker_EmailIsCiphertextAndFamilyNameIsClearAsync()
    {
        var session = NewSession(SessionFormat.Talk);
        session.AddSpeaker(SpeakerId.New(), Email(1), "Given-0001", "Family-0001").ShouldSucceed();
        await SaveAsync(session);
        IReadOnlyList<string> stored = [];

        await app.SeedAsync(_tenant, _organiser, async services =>
            stored = await services.GetRequiredService<CatalogDbContext>().Database.SqlQuery<string>(
                    $"SELECT unnest(ARRAY[email_protected, email_hash, given_name_protected, family_name]) AS \"Value\" FROM speakers WHERE id = {session.Speakers[0].Id.Value}")
                .ToListAsync(_ct).ConfigureAwait(true)).ConfigureAwait(true);

        stored.Should().SatisfyRespectively(
            email => email.Should().StartWith("yaf1:s.").And.NotContain("speaker-0001"),
            hash => hash.Should().NotBeNullOrEmpty().And.NotContain("speaker-0001"),
            givenName => givenName.Should().StartWith("yaf1:s.").And.NotContain("Given-0001"),
            familyName => familyName.Should().Be("Family-0001"));
    }

    [Fact]
    public async Task SessionWithSpeakers_RoundTripsThroughTheRepositoryAsync()
    {
        var session = NewSession(SessionFormat.Workshop);
        session.AddSpeaker(SpeakerId.New(), Email(2), "Given-0002", "Family-0002").ShouldSucceed();
        session.AddSpeaker(SpeakerId.New(), Email(3), "Given-0003", "Family-0003").ShouldSucceed();
        await SaveAsync(session);
        Session? found = null;

        await app.SeedAsync(_tenant, _organiser, async services =>
            found = await services.GetRequiredService<ISessionRepository>().FindAsync(session.Id, _ct).ConfigureAwait(true)).ConfigureAwait(true);

        found!.Speakers.Select(Clear).Should().BeEquivalentTo(session.Speakers.Select(Clear));
    }

    [Fact]
    public async Task SpeakerTables_AreUnderRowLevelSecurityAsync()
    {
        var session = NewSession(SessionFormat.Talk);
        session.AddSpeaker(SpeakerId.New(), Email(4), "Given-0004", "Family-0004").ShouldSucceed();
        await SaveAsync(session);
        var speaker = session.Speakers[0].Id.Value;
        IReadOnlyList<string> forced = [];
        IReadOnlyList<int> own = [];
        IReadOnlyList<int> other = [];

        await app.SeedAsync(_tenant, _organiser, async services => own = await CountAsync(services, speaker).ConfigureAwait(true)).ConfigureAwait(true);
        await app.SeedAsync(app.NewTenant(), _organiser, async services =>
        {
            forced = await services.GetRequiredService<CatalogDbContext>().Database.SqlQuery<string>(
                    $"SELECT c.relname AS \"Value\" FROM pg_class c JOIN pg_policies p ON p.tablename = c.relname AND p.policyname = 'yaf_tenant' WHERE c.relname IN ('speakers', 'yaf_subject_keys') AND c.relrowsecurity AND c.relforcerowsecurity")
                .ToListAsync(_ct).ConfigureAwait(true);
            other = await CountAsync(services, speaker).ConfigureAwait(true);
        }).ConfigureAwait(true);

        forced.Should().BeEquivalentTo(["speakers", "yaf_subject_keys"]);
        own.Should().Equal(1, 1);
        other.Should().Equal(0, 0);
    }

    private static Session NewSession(SessionFormat format)
    {
        var price = new Money(49m, Currency.FromCode("EUR").ShouldSucceed());
        return Session.Create(SessionId.New(), "Protected speakers", 30, format, price).ShouldSucceed();
    }

    private static EmailAddress Email(int index) => EmailAddress.Create(SyntheticData.Email(index, "speaker")).ShouldSucceed();

    private static (SpeakerId Id, string Email, string GivenName, string FamilyName) Clear(Speaker speaker) =>
        (speaker.Id, speaker.Email.Value, speaker.GivenName, speaker.FamilyName);

    // The speaker's row and its subject key, as the scope's tenant sees them with SQL under row-level security.
    private Task<List<int>> CountAsync(IServiceProvider services, Guid speaker) =>
        services.GetRequiredService<CatalogDbContext>().Database.SqlQuery<int>(
                $"SELECT unnest(ARRAY[(SELECT count(*) FROM speakers WHERE id = {speaker}), (SELECT count(*) FROM yaf_subject_keys WHERE subject_id = {speaker})])::int AS \"Value\"")
            .ToListAsync(_ct);

    private Task SaveAsync(Session session) =>
        app.SeedAsync(_tenant, _organiser, async services =>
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
        });
}
