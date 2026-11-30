using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using YAF.Core.Ids;
using YAF.Samples.Conference.Catalog.Application.Sessions.CreateSession;
using YAF.Samples.Conference.Catalog.Application.Sessions.GetSession;
using YAF.Samples.Conference.Catalog.Domain.Sessions;
using YAF.Samples.Conference.Catalog.Infrastructure.Persistence;
using YAF.Testing.Integration;

namespace YAF.Samples.Conference.Catalog.Api.IntegrationTests.Sessions;

// The sessions endpoints over HTTP, on PostgreSQL (16 §1, Exit 1 of M3). Each test starts the Catalog API over a database of its own
// and acts in a tenant of its own. No class fixture: it would be a public type of this test executable, which CA1515 refuses.
[Trait("Category", "Docker")]
public sealed class SessionEndpointsTests
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    #region create-then-get
    [Fact]
    public async Task CreateSession_ThenGetSession_ReturnsItAsync()
    {
        using var app = await StartAsync().ConfigureAwait(true);
        using var client = app.CreateClient();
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
        using var app = await StartAsync().ConfigureAwait(true);
        using var client = app.CreateClient();

        using var response = await client.PostAsJsonAsync("/api/v1/sessions", new CreateSessionCommand("", 12, "talk", 0m, "EUR"), _ct)
            .ConfigureAwait(true);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await CodeOfAsync(response).ConfigureAwait(true)).Should().Be(Session.Errors.TitleRequired.Code);
    }

    #region not-found
    [Fact]
    public async Task GetSession_Unknown_Is404ProblemAsync()
    {
        using var app = await StartAsync().ConfigureAwait(true);
        using var client = app.CreateClient();

        using var response = await client.GetAsync(new Uri($"/api/v1/sessions/{SessionId.New()}", UriKind.Relative), _ct).ConfigureAwait(true);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
        (await CodeOfAsync(response).ConfigureAwait(true)).Should().Be(Session.Errors.NotFound.Code);
    }
    #endregion

    #region start-app
    private static async Task<YafWebApplicationFactory<Program, CatalogDbContext>> StartAsync()
    {
        var app = new YafWebApplicationFactory<Program, CatalogDbContext>("catalog");
        await app.InitializeAsync().ConfigureAwait(true);
        app.ActAs(UserId.New(), app.NewTenant());
        return app;
    }
    #endregion

    private async Task<string?> CodeOfAsync(HttpResponseMessage response)
    {
        using var problem = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(_ct).ConfigureAwait(true), cancellationToken: _ct)
            .ConfigureAwait(true);
        return problem.RootElement.GetProperty("code").GetString();
    }
}
