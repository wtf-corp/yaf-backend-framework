using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using YAF.Testing.Integration;

namespace YAF.Samples.Conference.EndToEnd.Tests;

// The registration flow end to end under the AppHost, over HTTP only (16 §1.1, §5; 18 §2 row M8 exit; plan 0033, T27): an organiser publishes
// a session of one seat through Catalog, a registrar registers an attendee and submits a registration through Registrations, and the process
// manager's request and Catalog's answer travel over RabbitMQ. The timeout is not proved here: a test cannot wait 10 minutes nor move the
// AppHost's clock (plan 0033, deviation 5). Both act in a tenant of their own (ConferenceApp).
[Trait("Category", "E2E")]
[Trait("Category", "Docker")]
[Collection<ConferenceApp>]
public sealed class RegistrationFlowEndToEndTests(ConferenceApp app)
{
    private const string SeatLimitExceeded = "catalog.session.seat_limit_exceeded";
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(60);

    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Registration_IsConfirmedOverRabbitMqAsync()
    {
        using var registrations = Registrar();
        var session = await PublishSessionAsync(registrations, "Hexagonal architecture").ConfigureAwait(true);

        var registration = await SubmitAsync(registrations, session, "ada@example.com").ConfigureAwait(true);

        await ExpectAsync(registrations, registration, "Confirmed", reason: null).ConfigureAwait(true);
    }

    [Fact]
    public async Task SecondRegistrationForTheLastSeat_IsRejectedAsync()
    {
        using var registrations = Registrar();
        var session = await PublishSessionAsync(registrations, "Sagas in practice").ConfigureAwait(true);
        var first = await SubmitAsync(registrations, session, "grace@example.com").ConfigureAwait(true);
        await ExpectAsync(registrations, first, "Confirmed", reason: null).ConfigureAwait(true);

        var second = await SubmitAsync(registrations, session, "edsger@example.com").ConfigureAwait(true);

        await ExpectAsync(registrations, second, "Rejected", SeatLimitExceeded).ConfigureAwait(true);
    }

    private HttpClient Registrar() => app.CreateClient(
        ConferenceApp.Registrations, app.FlowTenant, app.TokenFor(ConferenceApp.Registrar, ConferenceApp.Registrations));

    // Creates and publishes a session of one seat through Catalog's API as the flow's organiser, waits until Registrations keeps its summary,
    // and returns its id.
    private async Task<string> PublishSessionAsync(HttpClient registrations, string title)
    {
        using var catalog = app.CreateClient(
            ConferenceApp.Catalog, app.FlowTenant, app.TokenFor(ConferenceApp.FlowOrganiser, ConferenceApp.Catalog));
        using var created = await catalog.PostAsJsonAsync(
            "/api/v1/sessions", new { title, capacity = 1, format = "talk", price = 0m, currency = "EUR" }, _ct).ConfigureAwait(true);
        created.StatusCode.Should().Be(HttpStatusCode.Created);
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>(_ct).ConfigureAwait(true)).GetProperty("id").GetString()!;
        using var published = await catalog.PostAsync(new Uri($"/api/v1/sessions/{id}/publish", UriKind.Relative), null, _ct)
            .ConfigureAwait(true);
        published.StatusCode.Should().Be(HttpStatusCode.NoContent);

        await Eventually.Async(
            async () =>
            {
                using var summary = await registrations.GetAsync(new Uri($"/api/v1/session-summaries/{id}", UriKind.Relative), _ct)
                    .ConfigureAwait(true);
                summary.StatusCode.Should().Be(HttpStatusCode.OK);
            },
            s_timeout,
            _ct).ConfigureAwait(true);
        return id;
    }

    // Registers an attendee with the email and submits their registration for the session; returns the registration's id.
    private async Task<string> SubmitAsync(HttpClient registrations, string session, string email)
    {
        using var attendee = await registrations.PostAsJsonAsync(
            "/api/v1/attendees", new { email, givenName = "Test", familyName = "Attendee", dietaryNote = (string?)null }, _ct)
            .ConfigureAwait(true);
        attendee.StatusCode.Should().Be(HttpStatusCode.Created);
        var attendeeId = (await attendee.Content.ReadFromJsonAsync<JsonElement>(_ct).ConfigureAwait(true)).GetProperty("id").GetString();

        using var submitted = await registrations.PostAsJsonAsync(
            "/api/v1/registrations", new { attendeeId, sessionId = session }, _ct).ConfigureAwait(true);
        submitted.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await submitted.Content.ReadFromJsonAsync<JsonElement>(_ct).ConfigureAwait(true)).GetProperty("id").GetString()!;
    }

    // Waits until GET /api/v1/registrations/{id} answers with the status and the reason.
    private async Task ExpectAsync(HttpClient registrations, string registration, string status, string? reason) =>
        await Eventually.Async(
            async () =>
            {
                using var response = await registrations.GetAsync(new Uri($"/api/v1/registrations/{registration}", UriKind.Relative), _ct)
                    .ConfigureAwait(true);
                response.StatusCode.Should().Be(HttpStatusCode.OK);
                var body = await response.Content.ReadFromJsonAsync<JsonElement>(_ct).ConfigureAwait(true);
                body.GetProperty("status").GetString().Should().Be(status);
                (body.GetProperty("reason").ValueKind == JsonValueKind.Null ? null : body.GetProperty("reason").GetString())
                    .Should().Be(reason);
            },
            s_timeout,
            _ct).ConfigureAwait(true);
}
