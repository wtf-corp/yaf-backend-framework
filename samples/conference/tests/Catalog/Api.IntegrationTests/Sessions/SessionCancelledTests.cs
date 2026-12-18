using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Core.Messaging;
using YAF.Samples.Conference.Catalog.Application.Authorization;
using YAF.Samples.Conference.Catalog.Application.Sessions.CreateSession;
using YAF.Samples.Conference.Catalog.Infrastructure.Persistence;
using YAF.Samples.Conference.Contracts.Catalog;
using YAF.Samples.Conference.Contracts.Registrations;
using YAF.Testing;
using YAF.Testing.Integration.Auth;
using SessionId = YAF.Samples.Conference.Catalog.Domain.Sessions.SessionId;

namespace YAF.Samples.Conference.Catalog.Api.IntegrationTests.Sessions;

// Cancelling a session (16 §1.1 CancelSession; 16 §3 integration events V1 and V2 side by side): the organiser's cancel writes one
// conference.catalog.session-cancelled.v1 and one .v2 to yaf_outbox in the command's unit of work, both keyed by the session, so that
// consumers that have not moved to V2 still hear of it; a refused cancel writes nothing. The rows are read with SQL, as the runtime role under
// the tenant's row-level security. Each test acts as a new organiser in a tenant of its own on the collection's host.
[Trait("Category", "Docker")]
[Collection<CatalogApiHost>]
public sealed class SessionCancelledTests
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly CatalogApiHost _app;
    private readonly TenantId _tenant;
    private readonly UserId _organiser = UserId.New();

    public SessionCancelledTests(CatalogApiHost app)
    {
        _app = app;
        _tenant = _app.NewTenant();
        _app.Auth.User(_organiser).InTenant(_tenant).With(Capabilities.Sessions.All);
    }

    [Fact]
    public async Task Cancel_PublishesBothVersionsWithTheSessionAsKeyAsync()
    {
        using var client = _app.CreateClient().As(_organiser, _tenant);
        var session = await CreatePublishedAsync(client).ConfigureAwait(true);

        using var cancelled = await CancelAsync(client, session).ConfigureAwait(true);
        await _app.Messaging.WaitForIdleAsync(_ct).ConfigureAwait(true);

        cancelled.StatusCode.Should().Be(HttpStatusCode.NoContent);
        _app.Messaging.Published<SessionCancelledV1>().Where(e => e.SessionId == session.Value).Should()
            .Equal(new SessionCancelledV1(session.Value));
        _app.Messaging.Published<SessionCancelledV2>().Where(e => e.SessionId == session.Value).Should()
            .Equal(new SessionCancelledV2(session.Value, _app.Clock.Now));
        (await QueryAsync<string>(
                $"SELECT type AS \"Value\" FROM yaf_outbox WHERE partition_key = {session.ToString()} AND type LIKE '%session-cancelled%' ORDER BY type")
            .ConfigureAwait(true)).Should().Equal("conference.catalog.session-cancelled.v1", "conference.catalog.session-cancelled.v2");
    }

    [Fact]
    public async Task Cancel_WithoutThePermission_Is403Async()
    {
        using var client = _app.CreateClient().As(_organiser, _tenant);
        var session = await CreatePublishedAsync(client).ConfigureAwait(true);
        var clerk = UserId.New();
        _app.Auth.User(clerk).InTenant(_tenant)
            .With(Capabilities.Sessions["view"], Capabilities.Sessions["manage"], Capabilities.Sessions["publish"]);
        using var clerkClient = _app.CreateClient().As(clerk, _tenant);

        using var refused = await CancelAsync(clerkClient, session).ConfigureAwait(true);
        await _app.Messaging.WaitForIdleAsync(_ct).ConfigureAwait(true);

        refused.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        CancelledFor(session).Should().BeEmpty();
    }

    [Fact]
    public async Task Cancel_OfADraft_IsRefusedAsync()
    {
        using var client = _app.CreateClient().As(_organiser, _tenant);
        var session = await CreateDraftAsync(client).ConfigureAwait(true);

        using var refused = await CancelAsync(client, session).ConfigureAwait(true);
        await _app.Messaging.WaitForIdleAsync(_ct).ConfigureAwait(true);

        refused.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await CodeOfAsync(refused).ConfigureAwait(true)).Should().Be("catalog.session.not_cancellable");
        CancelledFor(session).Should().BeEmpty();
    }

    [Fact]
    public async Task Cancel_Twice_IsRefusedAndPublishesNothingAsync()
    {
        using var client = _app.CreateClient().As(_organiser, _tenant);
        var session = await CreatePublishedAsync(client).ConfigureAwait(true);
        using var first = await CancelAsync(client, session).ConfigureAwait(true);

        using var refused = await CancelAsync(client, session).ConfigureAwait(true);
        await _app.Messaging.WaitForIdleAsync(_ct).ConfigureAwait(true);

        refused.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await CodeOfAsync(refused).ConfigureAwait(true)).Should().Be("catalog.session.not_cancellable");
        CancelledFor(session).Should().HaveCount(2);
        (await QueryAsync<int>(
                $"SELECT count(*)::int AS \"Value\" FROM yaf_outbox WHERE partition_key = {session.ToString()} AND type LIKE '%session-cancelled%'")
            .ConfigureAwait(true)).Should().Equal(2);
    }

    [Fact]
    public async Task ReserveSeat_OnACancelledSession_AnswersRejectedAsync()
    {
        using var client = _app.CreateClient().As(_organiser, _tenant);
        var session = await CreatePublishedAsync(client).ConfigureAwait(true);
        using var cancelled = await CancelAsync(client, session).ConfigureAwait(true);
        var registration = Guid.NewGuid();

        await _app.Messaging.DeliverAsync(
            new ReserveSeatRequestedV1(session.Value, registration), _tenant, new PrincipalRef(PrincipalKind.User, UserId.New()), ct: _ct)
            .ConfigureAwait(true);
        await _app.Messaging.WaitForIdleAsync(_ct).ConfigureAwait(true);

        cancelled.StatusCode.Should().Be(HttpStatusCode.NoContent);
        _app.Messaging.Published<SeatReservationRejectedV1>().Where(answer => answer.SessionId == session.Value).Should()
            .Equal(new SeatReservationRejectedV1(session.Value, registration, "catalog.session.not_open"));
    }

    // Both versions of the cancellation of the session, as the in-memory transport has sent them.
    private IReadOnlyList<IIntegrationEvent> CancelledFor(SessionId session) =>
    [
        .. _app.Messaging.Published<SessionCancelledV1>().Where(e => e.SessionId == session.Value),
        .. _app.Messaging.Published<SessionCancelledV2>().Where(e => e.SessionId == session.Value),
    ];

    private async Task<SessionId> CreateDraftAsync(HttpClient client)
    {
        using var created = await client.PostAsJsonAsync("/api/v1/sessions", new CreateSessionCommand("Cancelled", 30, "talk", 0m, "EUR"), _ct)
            .ConfigureAwait(true);
        created.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await created.Content.ReadFromJsonAsync<CreateSessionResponse>(_ct).ConfigureAwait(true))!.Id;
    }

    private async Task<SessionId> CreatePublishedAsync(HttpClient client)
    {
        var session = await CreateDraftAsync(client).ConfigureAwait(true);
        using var published = await client.PostAsync(new Uri($"/api/v1/sessions/{session}/publish", UriKind.Relative), null, _ct)
            .ConfigureAwait(true);
        published.StatusCode.Should().Be(HttpStatusCode.NoContent);
        return session;
    }

    private Task<HttpResponseMessage> CancelAsync(HttpClient client, SessionId session) =>
        client.PostAsync(new Uri($"/api/v1/sessions/{session}/cancel", UriKind.Relative), null, _ct);

    // The values the query returns, as the test's tenant reads them with SQL under row-level security.
    private async Task<IReadOnlyList<T>> QueryAsync<T>(FormattableString sql)
    {
        IReadOnlyList<T> values = [];
        await _app.SeedAsync(_tenant, Principal.User(_organiser), async services =>
            values = await services.GetRequiredService<CatalogDbContext>().Database.SqlQuery<T>(sql).ToListAsync(_ct).ConfigureAwait(true))
            .ConfigureAwait(true);
        return values;
    }

    private async Task<string?> CodeOfAsync(HttpResponseMessage response)
    {
        using var problem = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(_ct).ConfigureAwait(true), cancellationToken: _ct)
            .ConfigureAwait(true);
        return problem.RootElement.GetProperty("code").GetString();
    }
}
