using System.Net;
using System.Net.Http.Json;
using YAF.Core.Ids;
using YAF.Samples.Conference.Catalog.Application.Authorization;
using YAF.Samples.Conference.Catalog.Application.Sessions.CreateSession;
using YAF.Samples.Conference.Catalog.Application.Sessions.GetPublicProgramme;
using YAF.Testing.Integration.Auth;

namespace YAF.Samples.Conference.Catalog.Api.IntegrationTests.Sessions;

// The public programme, which anyone may read without a token (16 §3, anonymous requests). An anonymous caller names the tenant in the
// header X-Tenant-Id, the default of TenantResolution:Header; the tenant is taken as given and grants nothing, and the store still shows
// only that tenant's rows. Each test publishes sessions as an organiser of a tenant of its own (15 §3.2).
[Trait("Category", "Docker")]
[Collection<CatalogApiHost>]
public sealed class PublicProgrammeTests
{
    private const string Route = "/api/v1/programme";
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly CatalogApiHost _app;
    private readonly TenantId _tenant;
    private readonly UserId _organiser = UserId.New();

    public PublicProgrammeTests(CatalogApiHost app)
    {
        _app = app;
        _tenant = _app.NewTenant();
        _app.Auth.User(_organiser).InTenant(_tenant).With(Capabilities.Sessions.All);
    }

    [Fact]
    public async Task Programme_WithoutAToken_ListsThePublishedSessionsOfTheTenantAsync()
    {
        await CreateSessionAsync("Event storming", publish: true).ConfigureAwait(true);

        var programme = await ProgrammeAsync(_tenant, string.Empty).ConfigureAwait(true);

        programme.Items.Should().ContainSingle().Which.Should()
            .BeEquivalentTo(new { Title = "Event storming", Capacity = 12, Format = "workshop", Price = 120m, Currency = "EUR" });
        programme.HasMore.Should().BeFalse();
    }

    [Fact]
    public async Task Programme_LeavesOutDraftsAsync()
    {
        await CreateSessionAsync("Published talk", publish: true).ConfigureAwait(true);
        await CreateSessionAsync("Draft talk", publish: false).ConfigureAwait(true);

        var programme = await ProgrammeAsync(_tenant, string.Empty).ConfigureAwait(true);

        programme.Items.Select(session => session.Title).Should().Equal("Published talk");
    }

    [Fact]
    public async Task Programme_OfAnotherTenant_IsEmptyAsync()
    {
        await CreateSessionAsync("Event storming", publish: true).ConfigureAwait(true);

        var programme = await ProgrammeAsync(_app.NewTenant(), string.Empty).ConfigureAwait(true);

        programme.Items.Should().BeEmpty();
    }

    [Fact]
    public async Task Programme_IsPagedAndOrderedAsync()
    {
        await CreateSessionAsync("Charlie", publish: true).ConfigureAwait(true);
        await CreateSessionAsync("Alpha", publish: true).ConfigureAwait(true);
        await CreateSessionAsync("Bravo", publish: true).ConfigureAwait(true);

        var first = await ProgrammeAsync(_tenant, "?limit=2").ConfigureAwait(true);
        var second = await ProgrammeAsync(_tenant, "?offset=2&limit=2").ConfigureAwait(true);

        first.Items.Select(session => session.Title).Should().Equal("Alpha", "Bravo");
        first.HasMore.Should().BeTrue();
        second.Items.Select(session => session.Title).Should().Equal("Charlie");
        second.HasMore.Should().BeFalse();
    }

    // Reads the programme as an anonymous caller: no token, only the tenant header.
    private async Task<GetPublicProgrammeResponse> ProgrammeAsync(TenantId tenant, string query)
    {
        using var client = _app.CreateClient();
        client.DefaultRequestHeaders.Add("X-Tenant-Id", tenant.ToString());

        using var response = await client.GetAsync(new Uri(Route + query, UriKind.Relative), _ct).ConfigureAwait(true);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<GetPublicProgrammeResponse>(_ct).ConfigureAwait(true))!;
    }

    // Creates a session as the organiser, through the API, and publishes it when asked.
    private async Task CreateSessionAsync(string title, bool publish)
    {
        using var client = _app.CreateClient().As(_organiser, _tenant);
        using var created = await client.PostAsJsonAsync("/api/v1/sessions", new CreateSessionCommand(title, 12, "workshop", 120m, "EUR"), _ct)
            .ConfigureAwait(true);
        created.StatusCode.Should().Be(HttpStatusCode.Created);
        if (publish)
        {
            var id = (await created.Content.ReadFromJsonAsync<CreateSessionResponse>(_ct).ConfigureAwait(true))!.Id;
            using var published = await client.PostAsync(new Uri($"/api/v1/sessions/{id}/publish", UriKind.Relative), null, _ct)
                .ConfigureAwait(true);
            published.StatusCode.Should().Be(HttpStatusCode.NoContent);
        }
    }
}
