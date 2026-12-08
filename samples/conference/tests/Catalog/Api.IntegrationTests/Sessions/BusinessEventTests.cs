using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Samples.Conference.Catalog.Application.Authorization;
using YAF.Samples.Conference.Catalog.Application.Sessions.CreateSession;
using YAF.Samples.Conference.Catalog.Domain.Sessions;
using YAF.Samples.Conference.Catalog.Infrastructure.Persistence;
using YAF.Testing;
using YAF.Testing.Integration.Auth;

namespace YAF.Samples.Conference.Catalog.Api.IntegrationTests.Sessions;

// The business event session.published (16 §3; 05 §8): publishing a session stores one row in yaf_business_events with the unit of work's
// commit, naming the session by its id and the organiser by theirs, with no other data; a refused publication stores nothing. The rows are
// read with SQL, as the runtime role under the tenant's row-level security. Each test acts as a new organiser in a tenant of its own.
[Trait("Category", "Docker")]
[Collection<CatalogApiHost>]
public sealed class BusinessEventTests
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly CatalogApiHost _app;
    private readonly TenantId _tenant;
    private readonly UserId _organiser = UserId.New();

    public BusinessEventTests(CatalogApiHost app)
    {
        _app = app;
        _tenant = _app.NewTenant();
        _app.Auth.User(_organiser).InTenant(_tenant).With(Capabilities.Sessions.All);
    }

    [Fact]
    public async Task PublishSession_StoresSessionPublishedAsync()
    {
        using var client = _app.CreateClient().As(_organiser, _tenant);
        var session = await CreateSessionAsync(client).ConfigureAwait(true);

        using var published = await PublishAsync(client, session).ConfigureAwait(true);

        published.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await QueryAsync<string>($"SELECT code || ' ' || actor || ' ' || origin || ' ' || data::text AS \"Value\" FROM yaf_business_events WHERE subject_id = {session.Value}")
            .ConfigureAwait(true)).Should().Equal($"session.published user:{_organiser} http {{}}");
    }

    [Fact]
    public async Task PublishSession_Refused_StoresNothingAsync()
    {
        using var client = _app.CreateClient().As(_organiser, _tenant);
        var session = await CreateSessionAsync(client).ConfigureAwait(true);
        using var first = await PublishAsync(client, session).ConfigureAwait(true);

        using var refused = await PublishAsync(client, session).ConfigureAwait(true);

        refused.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await QueryAsync<int>($"SELECT count(*)::int AS \"Value\" FROM yaf_business_events WHERE subject_id = {session.Value}")
            .ConfigureAwait(true)).Should().Equal(1);
    }

    private async Task<SessionId> CreateSessionAsync(HttpClient client)
    {
        using var created = await client.PostAsJsonAsync("/api/v1/sessions", new CreateSessionCommand("Published", 30, "talk", 0m, "EUR"), _ct)
            .ConfigureAwait(true);
        created.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await created.Content.ReadFromJsonAsync<CreateSessionResponse>(_ct).ConfigureAwait(true))!.Id;
    }

    private Task<HttpResponseMessage> PublishAsync(HttpClient client, SessionId session) =>
        client.PostAsync(new Uri($"/api/v1/sessions/{session}/publish", UriKind.Relative), null, _ct);

    // The values the query returns, as the test's tenant reads them with SQL under row-level security.
    private async Task<IReadOnlyList<T>> QueryAsync<T>(FormattableString sql)
    {
        IReadOnlyList<T> values = [];
        await _app.SeedAsync(_tenant, Principal.User(_organiser), async services =>
            values = await services.GetRequiredService<CatalogDbContext>().Database.SqlQuery<T>(sql).ToListAsync(_ct).ConfigureAwait(true))
            .ConfigureAwait(true);
        return values;
    }
}
