using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using YAF.Core.Ids;
using YAF.Samples.Conference.Registrations.Application.Attendees.GetAttendee;
using YAF.Samples.Conference.Registrations.Application.Attendees.RegisterAttendee;
using YAF.Samples.Conference.Registrations.Application.Authorization;
using YAF.Samples.Conference.Registrations.Domain.Attendees;
using YAF.Testing;
using YAF.Testing.Integration.Auth;

namespace YAF.Samples.Conference.Registrations.Api.IntegrationTests.Attendees;

// The attendees endpoints over HTTP, on PostgreSQL (16 §3; 08 §1–2). The tests share the collection's Registrations API, and each acts as
// a new organiser in a tenant of its own, with a token of the test issuer (15 §3.2).
[Trait("Category", "Docker")]
[Collection<RegistrationsApiHost>]
public sealed class AttendeeEndpointsTests
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly RegistrationsApiHost _app;
    private readonly TenantId _tenant;
    private readonly UserId _organiser = UserId.New();

    public AttendeeEndpointsTests(RegistrationsApiHost app)
    {
        _app = app;
        _tenant = _app.NewTenant();
        _app.Auth.User(_organiser).InTenant(_tenant).With(Capabilities.Attendees.All);
    }

    [Fact]
    public async Task RegisterThenGet_ReturnsTheAttendeeAsync()
    {
        using var client = _app.CreateClient().As(_organiser, _tenant);
        var command = new RegisterAttendeeCommand(SyntheticData.Email(1), "Ada", "Lovelace", "No nuts");

        using var registered = await client.PostAsJsonAsync("/api/v1/attendees", command, _ct).ConfigureAwait(true);
        var attendee = await client.GetFromJsonAsync<GetAttendeeResponse>(registered.Headers.Location, _ct).ConfigureAwait(true);

        registered.StatusCode.Should().Be(HttpStatusCode.Created);
        attendee.Should().BeEquivalentTo(new { Email = SyntheticData.Email(1), GivenName = "Ada", FamilyName = "Lovelace", DietaryNote = "No nuts" });
    }

    [Fact]
    public async Task Get_Unknown_Is404ProblemAsync()
    {
        using var client = _app.CreateClient().As(_organiser, _tenant);

        using var response = await client.GetAsync(new Uri($"/api/v1/attendees/{AttendeeId.New()}", UriKind.Relative), _ct).ConfigureAwait(true);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
        using var problem = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(_ct).ConfigureAwait(true), cancellationToken: _ct)
            .ConfigureAwait(true);
        problem.RootElement.GetProperty("code").GetString().Should().Be(Attendee.Errors.NotFound.Code);
    }

    [Fact]
    public async Task Register_WithoutThePermission_Is403Async()
    {
        var viewer = UserId.New();
        _app.Auth.User(viewer).InTenant(_tenant).With(Capabilities.Attendees["view"]);
        using var client = _app.CreateClient().As(viewer, _tenant);

        using var response = await client.PostAsJsonAsync(
            "/api/v1/attendees", new RegisterAttendeeCommand(SyntheticData.Email(2), "Grace", "Hopper", null), _ct).ConfigureAwait(true);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }
}
