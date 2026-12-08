using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using YAF.Core.Ids;
using YAF.Samples.Conference.Catalog.Application.Authorization;
using YAF.Samples.Conference.Catalog.Application.Sessions.CreateSession;
using YAF.Samples.Conference.Catalog.Application.Sessions.ListSpeakers;
using YAF.Samples.Conference.Catalog.Domain.Sessions;
using YAF.Testing;
using YAF.Testing.Integration.Auth;

namespace YAF.Samples.Conference.Catalog.Api.IntegrationTests.Sessions;

// Listing a session's speakers over HTTP (16 §3; 05 §3, §6): the store sorts them by the family name it keeps in clear, and the read model
// returns the encrypted email and given name in clear through the helpers. Each test acts as a new organiser in a tenant of its own and
// adds the speakers through the API.
[Trait("Category", "Docker")]
[Collection<CatalogApiHost>]
public sealed class SpeakerListTests
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly CatalogApiHost _app;
    private readonly TenantId _tenant;
    private readonly UserId _organiser = UserId.New();

    public SpeakerListTests(CatalogApiHost app)
    {
        _app = app;
        _tenant = _app.NewTenant();
        _app.Auth.User(_organiser).InTenant(_tenant).With(Capabilities.Sessions.All);
    }

    [Fact]
    public async Task ListSpeakers_ReturnsClearEmailsSortedByFamilyNameAsync()
    {
        using var client = _app.CreateClient().As(_organiser, _tenant);
        var session = await CreateSessionWithSpeakersAsync(client).ConfigureAwait(true);

        using var response = await client.GetAsync(SpeakersOf(session), _ct).ConfigureAwait(true);
        var list = await response.Content.ReadFromJsonAsync<ListSpeakersResponse>(_ct).ConfigureAwait(true);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        list!.Items.Select(speaker => (speaker.FamilyName, speaker.GivenName, speaker.Email)).Should().Equal(
            ("Babbage", "Charles", SyntheticData.Email(2, "speaker")),
            ("Hopper", "Grace", SyntheticData.Email(3, "speaker")),
            ("Lovelace", "Ada", SyntheticData.Email(1, "speaker")));
        list.HasMore.Should().BeFalse();
    }

    [Fact]
    public async Task ListSpeakers_OtherTenantsSession_Is404Async()
    {
        using var organiser = _app.CreateClient().As(_organiser, _tenant);
        var session = await CreateSessionWithSpeakersAsync(organiser).ConfigureAwait(true);
        var (stranger, other) = (UserId.New(), _app.NewTenant());
        _app.Auth.User(stranger).InTenant(other).With(Capabilities.Sessions.All);
        using var client = _app.CreateClient().As(stranger, other);

        using var response = await client.GetAsync(SpeakersOf(session), _ct).ConfigureAwait(true);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await CodeOfAsync(response).ConfigureAwait(true)).Should().Be(Session.Errors.NotFound.Code);
    }

    [Fact]
    public async Task ListSpeakers_PagedAsync()
    {
        using var client = _app.CreateClient().As(_organiser, _tenant);
        var session = await CreateSessionWithSpeakersAsync(client).ConfigureAwait(true);

        var first = await PageAsync(client, session, "?limit=2").ConfigureAwait(true);
        var second = await PageAsync(client, session, "?offset=2&limit=2").ConfigureAwait(true);

        first.Items.Select(speaker => speaker.FamilyName).Should().Equal("Babbage", "Hopper");
        first.HasMore.Should().BeTrue();
        second.Items.Select(speaker => speaker.FamilyName).Should().Equal("Lovelace");
        second.HasMore.Should().BeFalse();
    }

    private static Uri SpeakersOf(SessionId session, string query = "") => new($"/api/v1/sessions/{session}/speakers{query}", UriKind.Relative);

    private async Task<ListSpeakersResponse> PageAsync(HttpClient client, SessionId session, string query)
    {
        using var response = await client.GetAsync(SpeakersOf(session, query), _ct).ConfigureAwait(true);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<ListSpeakersResponse>(_ct).ConfigureAwait(true))!;
    }

    // A workshop with three speakers, added in an order that is not the order of their family names.
    private async Task<SessionId> CreateSessionWithSpeakersAsync(HttpClient client)
    {
        using var created = await client.PostAsJsonAsync("/api/v1/sessions", new CreateSessionCommand("Speakers", 12, "workshop", 0m, "EUR"), _ct)
            .ConfigureAwait(true);
        var session = (await created.Content.ReadFromJsonAsync<CreateSessionResponse>(_ct).ConfigureAwait(true))!.Id;
        (int Index, string Given, string Family)[] speakers = [(1, "Ada", "Lovelace"), (2, "Charles", "Babbage"), (3, "Grace", "Hopper")];
        foreach (var (index, given, family) in speakers)
        {
            using var added = await client.PostAsJsonAsync(
                SpeakersOf(session), new { Email = SyntheticData.Email(index, "speaker"), GivenName = given, FamilyName = family }, _ct)
                .ConfigureAwait(true);
            added.StatusCode.Should().Be(HttpStatusCode.Created);
        }

        return session;
    }

    private async Task<string?> CodeOfAsync(HttpResponseMessage response)
    {
        using var problem = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(_ct).ConfigureAwait(true), cancellationToken: _ct)
            .ConfigureAwait(true);
        return problem.RootElement.GetProperty("code").GetString();
    }
}
