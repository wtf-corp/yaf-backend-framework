using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using YAF.Core.Ids;
using YAF.Samples.Conference.Catalog.Application.Sessions.CreateSession;
using YAF.Samples.Conference.Catalog.Application.Sessions.GetSession;
using YAF.Samples.Conference.Catalog.Domain.Sessions;

namespace YAF.Samples.Conference.Catalog.Api.IntegrationTests.Sessions;

// The sessions endpoints over HTTP, on PostgreSQL (16 §1, Exit 1 of M3). The tests share the collection's Catalog API, and each acts as
// a new user in a tenant of its own (15 §3).
[Trait("Category", "Docker")]
[Collection<CatalogApiHost>]
public sealed class SessionEndpointsTests
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    #region start-app
    private readonly CatalogApiHost _app;

    public SessionEndpointsTests(CatalogApiHost app)
    {
        _app = app;
        _app.ActAs(UserId.New(), _app.NewTenant());
    }
    #endregion

    #region create-then-get
    [Fact]
    public async Task CreateSession_ThenGetSession_ReturnsItAsync()
    {
        using var client = _app.CreateClient();
        var command = new CreateSessionCommand("Event storming", 12, "workshop", 120m, "EUR");

        using var created = await client.PostAsJsonAsync("/api/v1/sessions", command, _ct).ConfigureAwait(true);
        var session = await client.GetFromJsonAsync<GetSessionResponse>(created.Headers.Location, _ct).ConfigureAwait(true);

        created.StatusCode.Should().Be(HttpStatusCode.Created);
        session.Should().BeEquivalentTo(new { Title = "Event storming", Capacity = 12, Format = "workshop", Price = 120m, Currency = "EUR" });
    }
    #endregion

    [Fact]
    public async Task CreateSession_EmptyTitle_Is400WithTheCodeAsync()
    {
        using var client = _app.CreateClient();

        using var response = await client.PostAsJsonAsync("/api/v1/sessions", new CreateSessionCommand("", 12, "talk", 0m, "EUR"), _ct)
            .ConfigureAwait(true);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await CodeOfAsync(response).ConfigureAwait(true)).Should().Be(Session.Errors.TitleRequired.Code);
    }

    #region not-found
    [Fact]
    public async Task GetSession_Unknown_Is404ProblemAsync()
    {
        using var client = _app.CreateClient();

        using var response = await client.GetAsync(new Uri($"/api/v1/sessions/{SessionId.New()}", UriKind.Relative), _ct).ConfigureAwait(true);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
        (await CodeOfAsync(response).ConfigureAwait(true)).Should().Be(Session.Errors.NotFound.Code);
    }
    #endregion

    private async Task<string?> CodeOfAsync(HttpResponseMessage response)
    {
        using var problem = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(_ct).ConfigureAwait(true), cancellationToken: _ct)
            .ConfigureAwait(true);
        return problem.RootElement.GetProperty("code").GetString();
    }
}
