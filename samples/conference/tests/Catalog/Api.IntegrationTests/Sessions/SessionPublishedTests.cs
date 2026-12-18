using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Samples.Conference.Catalog.Application.Authorization;
using YAF.Samples.Conference.Catalog.Application.Sessions.CreateSession;
using YAF.Samples.Conference.Catalog.Infrastructure.Persistence;
using YAF.Samples.Conference.Contracts.Catalog;
using YAF.Testing;
using YAF.Testing.Integration.Auth;
using ContractSessionId = YAF.Samples.Conference.Contracts.Catalog.SessionId;
using SessionId = YAF.Samples.Conference.Catalog.Domain.Sessions.SessionId;

namespace YAF.Samples.Conference.Catalog.Api.IntegrationTests.Sessions;

// The integration event conference.catalog.session-published.v1 (16 §1.1; 06 §3, §8 outbox 1): publishing a session writes one row to
// yaf_outbox in the command's unit of work, with the organiser as the envelope's initiator, and the relay sends it on the in-memory
// transport; a refused publication writes nothing. The rows are read with SQL, as the runtime role under the tenant's row-level security.
// Each test acts as a new organiser in a tenant of its own, and the host is shared, so the events are told apart by the session's id.
[Trait("Category", "Docker")]
[Collection<CatalogApiHost>]
public sealed class SessionPublishedTests
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly CatalogApiHost _app;
    private readonly TenantId _tenant;
    private readonly UserId _organiser = UserId.New();

    public SessionPublishedTests(CatalogApiHost app)
    {
        _app = app;
        _tenant = _app.NewTenant();
        _app.Auth.User(_organiser).InTenant(_tenant).With(Capabilities.Sessions.All);
    }

    [Fact]
    public async Task PublishSession_PublishesSessionPublishedV1WithTheOrganiserAsInitiatorAsync()
    {
        using var client = _app.CreateClient().As(_organiser, _tenant);
        var session = await CreateSessionAsync(client).ConfigureAwait(true);

        using var published = await PublishAsync(client, session).ConfigureAwait(true);
        await _app.Messaging.WaitForIdleAsync(_ct).ConfigureAwait(true);

        published.StatusCode.Should().Be(HttpStatusCode.NoContent);
        PublishedFor(session).Should().Equal(new SessionPublishedV1(ContractSessionId.From(session.Value), "Published", null, 30));
        (await QueryAsync<string>($"SELECT envelope->>'yafinitiator' AS \"Value\" FROM yaf_outbox WHERE partition_key = {session.ToString()}")
            .ConfigureAwait(true)).Should().Equal($"user:{_organiser}");
    }

    // The wire of the contract's session id: a JSON string, the session's guid in format D, as the generated converter of a typed id and
    // System.Text.Json's own of a Guid both write it. It holds before and after SessionPublishedV1 carried a Guid (plan 0033, T39).
    [Fact]
    public async Task Publish_WritesTheSessionIdAsAPlainGuidStringAsync()
    {
        using var client = _app.CreateClient().As(_organiser, _tenant);
        var session = await CreateSessionAsync(client).ConfigureAwait(true);

        using var published = await PublishAsync(client, session).ConfigureAwait(true);
        await _app.Messaging.WaitForIdleAsync(_ct).ConfigureAwait(true);

        published.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await QueryAsync<string>(
                $"SELECT (envelope->'data'->'sessionId')::text AS \"Value\" FROM yaf_outbox WHERE partition_key = {session.ToString()}")
            .ConfigureAwait(true)).Should().Equal($"\"{session.Value:D}\"");
    }

    [Fact]
    public async Task PublishSession_ThatFails_PublishesNothingAsync()
    {
        using var client = _app.CreateClient().As(_organiser, _tenant);
        var session = await CreateSessionAsync(client).ConfigureAwait(true);
        using var first = await PublishAsync(client, session).ConfigureAwait(true);

        using var refused = await PublishAsync(client, session).ConfigureAwait(true);
        await _app.Messaging.WaitForIdleAsync(_ct).ConfigureAwait(true);

        refused.StatusCode.Should().Be(HttpStatusCode.Conflict);
        PublishedFor(session).Should().ContainSingle();
        (await QueryAsync<int>($"SELECT count(*)::int AS \"Value\" FROM yaf_outbox WHERE partition_key = {session.ToString()}")
            .ConfigureAwait(true)).Should().Equal(1);
    }

    private IReadOnlyList<SessionPublishedV1> PublishedFor(SessionId session) =>
        [.. _app.Messaging.Published<SessionPublishedV1>().Where(e => e.SessionId.Value == session.Value)];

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
