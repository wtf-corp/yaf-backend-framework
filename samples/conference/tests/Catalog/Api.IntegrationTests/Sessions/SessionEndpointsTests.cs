using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Samples.Conference.Catalog.Application.Authorization;
using YAF.Samples.Conference.Catalog.Application.Sessions;
using YAF.Samples.Conference.Catalog.Application.Sessions.CreateSession;
using YAF.Samples.Conference.Catalog.Application.Sessions.GetSession;
using YAF.Samples.Conference.Catalog.Domain.Sessions;
using YAF.Testing.Integration.Auth;

namespace YAF.Samples.Conference.Catalog.Api.IntegrationTests.Sessions;

// The sessions endpoints over HTTP, on PostgreSQL (16 §1, Exit 1 of M3). The tests share the collection's Catalog API, and each acts as
// a new organiser in a tenant of its own, with a token of the test issuer (15 §3.2).
[Trait("Category", "Docker")]
[Collection<CatalogApiHost>]
public sealed class SessionEndpointsTests
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    #region start-app
    private readonly CatalogApiHost _app;
    private readonly TenantId _tenant;
    private readonly UserId _organiser = UserId.New();

    public SessionEndpointsTests(CatalogApiHost app)
    {
        _app = app;
        _tenant = _app.NewTenant();
        _app.Auth.User(_organiser).InTenant(_tenant).With(Capabilities.Sessions.All);
    }
    #endregion

    #region create-then-get
    [Fact]
    public async Task CreateSession_ThenGetSession_ReturnsItAsync()
    {
        using var client = _app.CreateClient().As(_organiser, _tenant);
        var command = new CreateSessionCommand("Event storming", 12, "workshop", 120m, "EUR");

        using var created = await client.PostAsJsonAsync("/api/v1/sessions", command, _ct).ConfigureAwait(true);
        var session = await client.GetFromJsonAsync<GetSessionResponse>(created.Headers.Location, _ct).ConfigureAwait(true);

        created.StatusCode.Should().Be(HttpStatusCode.Created);
        session.Should().BeEquivalentTo(new { Title = "Event storming", Capacity = 12, Format = "workshop", Price = 120m, Currency = "EUR" });
    }
    #endregion

    [Fact]
    public async Task CreateSession_WithoutAToken_Is401Async()
    {
        using var client = _app.CreateClient();

        using var response = await client.PostAsJsonAsync("/api/v1/sessions", ValidCommand(), _ct).ConfigureAwait(true);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task CreateSession_WithoutThePermission_Is403Async()
    {
        var viewer = UserId.New();
        _app.Auth.User(viewer).InTenant(_tenant).With(Capabilities.Sessions["view"]);
        using var client = _app.CreateClient().As(viewer, _tenant);

        using var response = await client.PostAsJsonAsync("/api/v1/sessions", ValidCommand(), _ct).ConfigureAwait(true);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task PublishSession_WithThePermission_PublishesAsync()
    {
        using var client = _app.CreateClient().As(_organiser, _tenant);
        using var created = await client.PostAsJsonAsync("/api/v1/sessions", ValidCommand(), _ct).ConfigureAwait(true);
        var id = (await created.Content.ReadFromJsonAsync<CreateSessionResponse>(_ct).ConfigureAwait(true))!.Id;

        using var published = await client.PostAsync(new Uri($"/api/v1/sessions/{id}/publish", UriKind.Relative), null, _ct).ConfigureAwait(true);

        published.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await StatusOfAsync(id).ConfigureAwait(true)).Should().Be(SessionStatus.Published);
    }

    [Fact]
    public async Task CreateSession_EmptyTitle_Is400WithTheCodeAsync()
    {
        using var client = _app.CreateClient().As(_organiser, _tenant);

        using var response = await client.PostAsJsonAsync("/api/v1/sessions", new CreateSessionCommand("", 12, "talk", 0m, "EUR"), _ct)
            .ConfigureAwait(true);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await CodeOfAsync(response).ConfigureAwait(true)).Should().Be(Session.Errors.TitleRequired.Code);
    }

    #region not-found
    [Fact]
    public async Task GetSession_Unknown_Is404ProblemAsync()
    {
        using var client = _app.CreateClient().As(_organiser, _tenant);

        using var response = await client.GetAsync(new Uri($"/api/v1/sessions/{SessionId.New()}", UriKind.Relative), _ct).ConfigureAwait(true);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
        (await CodeOfAsync(response).ConfigureAwait(true)).Should().Be(Session.Errors.NotFound.Code);
    }
    #endregion

    private static CreateSessionCommand ValidCommand() => new("Event storming", 12, "workshop", 120m, "EUR");

    // Reads the stored session through the app's repository, in the test's tenant.
    private async Task<SessionStatus?> StatusOfAsync(SessionId id)
    {
        SessionStatus? status = null;
        await _app.SeedAsync(_tenant, Principal.User(_organiser), async services =>
            status = (await services.GetRequiredService<ISessionRepository>().FindAsync(id, _ct).ConfigureAwait(true))?.Status).ConfigureAwait(true);
        return status;
    }

    private async Task<string?> CodeOfAsync(HttpResponseMessage response)
    {
        using var problem = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(_ct).ConfigureAwait(true), cancellationToken: _ct)
            .ConfigureAwait(true);
        return problem.RootElement.GetProperty("code").GetString();
    }
}
