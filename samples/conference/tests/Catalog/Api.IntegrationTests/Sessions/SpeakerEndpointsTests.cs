using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Domain.ValueObjects;
using YAF.Samples.Conference.Catalog.Application.Authorization;
using YAF.Samples.Conference.Catalog.Application.Sessions;
using YAF.Samples.Conference.Catalog.Application.Sessions.AddSpeaker;
using YAF.Samples.Conference.Catalog.Application.Sessions.CreateSession;
using YAF.Samples.Conference.Catalog.Domain.Sessions;
using YAF.Samples.Conference.Catalog.Infrastructure.Persistence;
using YAF.Testing;
using YAF.Testing.Integration.Auth;

namespace YAF.Samples.Conference.Catalog.Api.IntegrationTests.Sessions;

// Adding a speaker to a session over HTTP (16 §3; 04 §3–4; 08 §1). Each test acts as a new organiser in a tenant of its own; the stored
// speaker is read back with SQL, as the runtime role under the tenant's row-level security, to show that its email is stored encrypted.
[Trait("Category", "Docker")]
[Collection<CatalogApiHost>]
public sealed class SpeakerEndpointsTests
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly CatalogApiHost _app;
    private readonly TenantId _tenant;
    private readonly UserId _organiser = UserId.New();

    public SpeakerEndpointsTests(CatalogApiHost app)
    {
        _app = app;
        _tenant = _app.NewTenant();
        _app.Auth.User(_organiser).InTenant(_tenant).With(Capabilities.Sessions.All);
    }

    [Fact]
    public async Task AddSpeaker_ByOrganiser_Is201AndStoredEncryptedAsync()
    {
        using var client = _app.CreateClient().As(_organiser, _tenant);
        var session = await CreateSessionAsync(client).ConfigureAwait(true);

        using var response = await client.PostAsJsonAsync(SpeakersOf(session), Command(SyntheticData.Email(1, "speaker")), _ct).ConfigureAwait(true);
        var speaker = (await response.Content.ReadFromJsonAsync<AddSpeakerResponse>(_ct).ConfigureAwait(true))!.Id;

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        response.Headers.Location.Should().Be(SpeakersOf(session));
        (await StoredAsync(speaker).ConfigureAwait(true)).Should().SatisfyRespectively(
            email => email.Should().StartWith("yaf1:s.").And.NotContain("speaker-0001"),
            familyName => familyName.Should().Be("Lovelace"));
    }

    [Fact]
    public async Task AddSpeaker_WithoutPermission_Is403Async()
    {
        using var organiser = _app.CreateClient().As(_organiser, _tenant);
        var session = await CreateSessionAsync(organiser).ConfigureAwait(true);
        var viewer = UserId.New();
        _app.Auth.User(viewer).InTenant(_tenant).With(Capabilities.Sessions["view"]);
        using var client = _app.CreateClient().As(viewer, _tenant);

        using var response = await client.PostAsJsonAsync(SpeakersOf(session), Command(SyntheticData.Email(2, "speaker")), _ct).ConfigureAwait(true);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task AddSpeaker_InvalidEmail_Is400Async()
    {
        using var client = _app.CreateClient().As(_organiser, _tenant);
        var session = await CreateSessionAsync(client).ConfigureAwait(true);

        using var response = await client.PostAsJsonAsync(SpeakersOf(session), Command("not an address"), _ct).ConfigureAwait(true);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await CodeOfAsync(response).ConfigureAwait(true)).Should().Be(ValueObjectErrors.InvalidEmailAddress.Code);
    }

    [Fact]
    public async Task AddSpeaker_MissingGivenName_Is400Async()
    {
        using var client = _app.CreateClient().As(_organiser, _tenant);
        var session = await CreateSessionAsync(client).ConfigureAwait(true);

        using var response = await client.PostAsJsonAsync(SpeakersOf(session), new { Email = SyntheticData.Email(3, "speaker"), FamilyName = "Lovelace" }, _ct)
            .ConfigureAwait(true);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await CodeOfAsync(response).ConfigureAwait(true)).Should().Be("catalog.add_speaker_validator.given_name_required");
    }

    // The longest given name the validator takes, in characters of three UTF-8 bytes each, fits the encrypted column and reads back whole.
    [Fact]
    public async Task AddSpeaker_LongestGivenName_IsStoredAndReadBackAsync()
    {
        using var client = _app.CreateClient().As(_organiser, _tenant);
        var session = await CreateSessionAsync(client).ConfigureAwait(true);
        var givenName = new string('€', 100);

        using var response = await client.PostAsJsonAsync(
            SpeakersOf(session), new { Email = SyntheticData.Email(4, "speaker"), GivenName = givenName, FamilyName = new string('L', 100) }, _ct)
            .ConfigureAwait(true);
        Session? found = null;
        await _app.SeedAsync(_tenant, Principal.User(_organiser), async services =>
            found = await services.GetRequiredService<ISessionRepository>().FindAsync(session, _ct).ConfigureAwait(true)).ConfigureAwait(true);

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        found!.Speakers.Should().ContainSingle().Which.GivenName.Should().Be(givenName);
    }

    private static Uri SpeakersOf(SessionId session) => new($"/api/v1/sessions/{session}/speakers", UriKind.Relative);

    private static object Command(string email) => new { Email = email, GivenName = "Ada", FamilyName = "Lovelace" };

    private async Task<SessionId> CreateSessionAsync(HttpClient client)
    {
        using var created = await client.PostAsJsonAsync("/api/v1/sessions", new CreateSessionCommand("Speakers", 30, "talk", 0m, "EUR"), _ct)
            .ConfigureAwait(true);
        return (await created.Content.ReadFromJsonAsync<CreateSessionResponse>(_ct).ConfigureAwait(true))!.Id;
    }

    private async Task<string?> CodeOfAsync(HttpResponseMessage response)
    {
        using var problem = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(_ct).ConfigureAwait(true), cancellationToken: _ct)
            .ConfigureAwait(true);
        return problem.RootElement.GetProperty("code").GetString();
    }

    // The speaker's stored email and family name, as the test's tenant reads them with SQL.
    private async Task<IReadOnlyList<string>> StoredAsync(SpeakerId speaker)
    {
        IReadOnlyList<string> stored = [];
        await _app.SeedAsync(_tenant, Principal.User(_organiser), async services =>
            stored = await services.GetRequiredService<CatalogDbContext>().Database.SqlQuery<string>(
                    $"SELECT unnest(ARRAY[email_protected, family_name]) AS \"Value\" FROM speakers WHERE id = {speaker.Value}")
                .ToListAsync(_ct).ConfigureAwait(true)).ConfigureAwait(true);
        return stored;
    }
}
