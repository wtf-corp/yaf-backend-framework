using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Samples.Conference.Registrations.Application.Sessions;
using YAF.Samples.Conference.Registrations.Domain.Registrations;
using YAF.Samples.Conference.Registrations.Infrastructure.Persistence;
using YAF.Samples.Conference.Registrations.Infrastructure.Persistence.DataModel;

namespace YAF.Samples.Conference.Registrations.Api.IntegrationTests.Sessions;

// The table of session summaries, Registrations' projection of Catalog's published sessions (16 §1.1), in the database the migrator set up
// (05 §9), as the runtime role under the tenant's row-level security. The test saves the context as the unit of work does; the store never
// saves.
[Trait("Category", "Docker")]
[Collection<RegistrationsApiHost>]
public sealed class SessionSummariesTests(RegistrationsApiHost app)
{
    private static readonly DateTimeOffset s_start = new(2027, 3, 4, 9, 0, 0, TimeSpan.Zero);
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = app.NewTenant();
    private readonly Principal _actor = Principal.User(UserId.New());

    [Fact]
    public async Task Upsert_UnknownSession_InsertsItAsync()
    {
        var summary = new SessionSummary(SessionId.New(), "Event storming", s_start, 30);

        await UpsertAsync(_tenant, summary).ConfigureAwait(true);

        var stored = await ReadAsync(_tenant, summary.SessionId).ConfigureAwait(true);
        stored.Should().ContainSingle().Which.Should().BeEquivalentTo(
            new { SessionId = summary.SessionId.Value, summary.Title, summary.StartsAt, summary.Capacity, TenantId = _tenant.Value });
    }

    [Fact]
    public async Task Upsert_KnownSession_UpdatesTitleStartAndCapacityAsync()
    {
        var id = SessionId.New();
        await UpsertAsync(_tenant, new SessionSummary(id, "Event storming", null, 30)).ConfigureAwait(true);

        await UpsertAsync(_tenant, new SessionSummary(id, "Event storming, hands on", s_start, 24)).ConfigureAwait(true);

        var stored = await ReadAsync(_tenant, id).ConfigureAwait(true);
        stored.Should().ContainSingle().Which.Should().BeEquivalentTo(
            new { SessionId = id.Value, Title = "Event storming, hands on", StartsAt = (DateTimeOffset?)s_start, Capacity = 24 });
    }

    [Fact]
    public async Task OtherTenant_DoesNotSeeItAsync()
    {
        var summary = new SessionSummary(SessionId.New(), "Event storming", s_start, 30);
        await UpsertAsync(_tenant, summary).ConfigureAwait(true);

        var stored = await ReadAsync(app.NewTenant(), summary.SessionId).ConfigureAwait(true);

        stored.Should().BeEmpty();
    }

    // Upserts in a scope of its own and saves, as the unit of work of the command that upserts would.
    private Task UpsertAsync(TenantId tenant, SessionSummary summary) =>
        app.SeedAsync(tenant, _actor, async services =>
        {
            await services.GetRequiredService<ISessionSummaries>().UpsertAsync(summary, _ct).ConfigureAwait(true);
            await services.GetRequiredService<RegistrationsDbContext>().SaveChangesAsync(_ct).ConfigureAwait(true);
        });

    // The rows of the session that the tenant sees, read in a new scope.
    private async Task<IReadOnlyList<SessionSummaryData>> ReadAsync(TenantId tenant, SessionId id)
    {
        IReadOnlyList<SessionSummaryData> rows = [];
        await app.SeedAsync(tenant, _actor, async services =>
            rows = await services.GetRequiredService<RegistrationsDbContext>().SessionSummaries.AsNoTracking()
                .Where(row => row.SessionId == id.Value)
                .ToListAsync(_ct)
                .ConfigureAwait(true)).ConfigureAwait(true);
        return rows;
    }
}
