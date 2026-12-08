using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using YAF.Core.Ids;
using YAF.Samples.Conference.Catalog.Application.Authorization;
using YAF.Samples.Conference.Catalog.Application.Sessions.CreateSession;
using YAF.Samples.Conference.Catalog.Domain.Sessions;
using YAF.Testing;
using YAF.Testing.Integration.Auth;

namespace YAF.Samples.Conference.Catalog.Api.IntegrationTests.Persistence;

// A session's speakers survive a reload (16 §3; 05 §3, §6): each request restores the session from the database in a scope of its own, with
// its speakers and their decrypted emails, so the duplicate check of Session.AddSpeaker sees a speaker an earlier request stored. The test
// acts as a new organiser in a tenant of its own on the collection's host.
[Trait("Category", "Docker")]
[Collection<CatalogApiHost>]
public sealed class SpeakerReloadTests
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly CatalogApiHost _app;
    private readonly TenantId _tenant;
    private readonly UserId _organiser = UserId.New();

    public SpeakerReloadTests(CatalogApiHost app)
    {
        _app = app;
        _tenant = _app.NewTenant();
        _app.Auth.User(_organiser).InTenant(_tenant).With(Capabilities.Sessions.All);
    }

    [Fact]
    public async Task AddSpeaker_DuplicateAfterReload_IsRefusedAsync()
    {
        using var client = _app.CreateClient().As(_organiser, _tenant);
        var session = await CreateSessionAsync(client).ConfigureAwait(true);
        var speaker = new { Email = SyntheticData.Email(1, "speaker"), GivenName = "Ada", FamilyName = "Lovelace" };
        using var first = await client.PostAsJsonAsync(SpeakersOf(session), speaker, _ct).ConfigureAwait(true);

        using var second = await client.PostAsJsonAsync(SpeakersOf(session), speaker, _ct).ConfigureAwait(true);

        first.StatusCode.Should().Be(HttpStatusCode.Created);
        second.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await CodeOfAsync(second).ConfigureAwait(true)).Should().Be(Session.Errors.SpeakerDuplicate.Code);
    }

    private static Uri SpeakersOf(SessionId session) => new($"/api/v1/sessions/{session}/speakers", UriKind.Relative);

    private async Task<SessionId> CreateSessionAsync(HttpClient client)
    {
        using var created = await client.PostAsJsonAsync("/api/v1/sessions", new CreateSessionCommand("Reloaded", 30, "talk", 0m, "EUR"), _ct)
            .ConfigureAwait(true);
        created.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await created.Content.ReadFromJsonAsync<CreateSessionResponse>(_ct).ConfigureAwait(true))!.Id;
    }

    private async Task<string?> CodeOfAsync(HttpResponseMessage response)
    {
        using var problem = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(_ct).ConfigureAwait(true), cancellationToken: _ct)
            .ConfigureAwait(true);
        return problem.RootElement.GetProperty("code").GetString();
    }
}
