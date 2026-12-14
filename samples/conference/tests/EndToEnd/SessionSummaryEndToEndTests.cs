using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using YAF.Core.Ids;
using YAF.Testing.Integration;

namespace YAF.Samples.Conference.EndToEnd.Tests;

// The sample end to end under its AppHost, over HTTP only (15 §2; 06 §8 item 6; 18 §2 row M7; plan 0028, T28): a session an organiser
// creates and publishes through Catalog reaches Registrations' summary of it over RabbitMQ, and is read back through Registrations' API.
// Each organiser acts in a tenant of their own (ConferenceApp).
[Trait("Category", "E2E")]
[Trait("Category", "Docker")]
[Collection<ConferenceApp>]
public sealed class SessionSummaryEndToEndTests(ConferenceApp app)
{
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(60);

    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    [Fact]
    public async Task PublishedSession_ReachesTheSummaryOfRegistrationsAsync()
    {
        var session = await PublishSessionAsync(ConferenceApp.SummaryOrganiser, app.SummaryTenant, "Domain modelling", 30)
            .ConfigureAwait(true);
        using var registrations = app.CreateClient(
            ConferenceApp.Registrations,
            app.SummaryTenant,
            app.TokenFor(ConferenceApp.SummaryOrganiser, ConferenceApp.Registrations));

        var summary = default(JsonElement);
        await Eventually.Async(
            async () =>
            {
                using var response = await registrations.GetAsync(new Uri($"/api/v1/session-summaries/{session}", UriKind.Relative), _ct)
                    .ConfigureAwait(true);
                response.StatusCode.Should().Be(HttpStatusCode.OK);
                summary = await response.Content.ReadFromJsonAsync<JsonElement>(_ct).ConfigureAwait(true);
            },
            s_timeout,
            _ct).ConfigureAwait(true);

        summary.GetProperty("title").GetString().Should().Be("Domain modelling");
        summary.GetProperty("capacity").GetInt32().Should().Be(30);
    }

    // A token of the right issuer, subject and audience, signed with a key the APIs were not given.
    [Theory]
    [InlineData(ConferenceApp.Catalog, "/api/v1/sessions/")]
    [InlineData(ConferenceApp.Registrations, "/api/v1/session-summaries/")]
    public async Task UnknownToken_IsRejectedAsync(string service, string route)
    {
        var token = ConferenceApp.CreateToken(ConferenceApp.SummaryOrganiser, service, RandomNumberGenerator.GetBytes(32));
        using var client = app.CreateClient(service, app.SummaryTenant, token);

        using var response = await client.GetAsync(new Uri($"{route}{Guid.NewGuid()}", UriKind.Relative), _ct).ConfigureAwait(true);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task PublicProgramme_ListsThePublishedSessionAsync()
    {
        var session = await PublishSessionAsync(ConferenceApp.ProgrammeOrganiser, app.ProgrammeTenant, "Event storming", 12)
            .ConfigureAwait(true);
        using var anonymous = app.CreateClient(ConferenceApp.Catalog, app.ProgrammeTenant);

        var programme = await anonymous.GetFromJsonAsync<JsonElement>("/api/v1/programme", _ct).ConfigureAwait(true);

        programme.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetString()).Should().Contain(session);
    }

    // Creates a session through Catalog's API as the organiser in the tenant, publishes it, and returns its id.
    private async Task<string> PublishSessionAsync(string organiser, TenantId tenant, string title, int capacity)
    {
        using var catalog = app.CreateClient(ConferenceApp.Catalog, tenant, app.TokenFor(organiser, ConferenceApp.Catalog));
        using var created = await catalog.PostAsJsonAsync(
            "/api/v1/sessions", new { title, capacity, format = "talk", price = 0m, currency = "EUR" }, _ct).ConfigureAwait(true);
        created.StatusCode.Should().Be(HttpStatusCode.Created);
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>(_ct).ConfigureAwait(true)).GetProperty("id").GetString();

        using var published = await catalog.PostAsync(new Uri($"/api/v1/sessions/{id}/publish", UriKind.Relative), null, _ct)
            .ConfigureAwait(true);
        published.StatusCode.Should().Be(HttpStatusCode.NoContent);
        return id!;
    }
}
