using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Context;
using YAF.Application.UnitOfWork;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Samples.Conference.Registrations.Application.Attendees.RegisterAttendee;
using YAF.Samples.Conference.Registrations.Application.Authorization;
using YAF.Samples.Conference.Registrations.Application.Registrations;
using YAF.Samples.Conference.Registrations.Application.Sessions;
using YAF.Samples.Conference.Registrations.Domain.Attendees;
using YAF.Samples.Conference.Registrations.Domain.Registrations;
using YAF.Samples.Conference.Registrations.Infrastructure.Persistence;
using YAF.Testing;
using YAF.Testing.Integration.Auth;

namespace YAF.Samples.Conference.Registrations.Api.IntegrationTests.Registrations;

// Submitting a registration over HTTP, on PostgreSQL (16 §1.1, §3; 08 §1–2). Each test registers an attendee and stores a session summary
// in a tenant of its own, as RegisterAttendee and the consumer of SessionPublishedV1 would, then submits as a new user of that tenant who may
// submit and nothing else. The body carries both ids as bare guid strings.
[Trait("Category", "Docker")]
[Collection<RegistrationsApiHost>]
public sealed class SubmitRegistrationTests
{
    private const string Path = "/api/v1/registrations";
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly RegistrationsApiHost _app;
    private readonly TenantId _tenant;
    private readonly UserId _attendee = UserId.New();

    public SubmitRegistrationTests(RegistrationsApiHost app)
    {
        _app = app;
        _tenant = _app.NewTenant();
        _app.Auth.User(_attendee).InTenant(_tenant).With(Capabilities.Registrations["submit"]);
    }

    [Fact]
    public async Task Post_CreatesAPendingRegistrationAndAnswers201WithItsLocationAsync()
    {
        var attendee = await RegisterAttendeeAsync(_tenant).ConfigureAwait(true);
        var session = await StoreSessionAsync(_tenant).ConfigureAwait(true);
        using var client = _app.CreateClient().As(_attendee, _tenant);

        using var response = await client.PostAsJsonAsync(Path, new { attendeeId = attendee.Value, sessionId = session.Value }, _ct)
            .ConfigureAwait(true);

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        using var body = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(_ct).ConfigureAwait(true), cancellationToken: _ct)
            .ConfigureAwait(true);
        var id = RegistrationId.From(body.RootElement.GetProperty("id").GetGuid());
        response.Headers.Location.Should().Be(new Uri($"{Path}/{id}", UriKind.Relative));
        var stored = await FindAsync(id).ConfigureAwait(true);
        stored.Should().BeEquivalentTo(new { Id = id, AttendeeId = attendee, SessionId = session, Status = RegistrationStatus.Pending, Reason = (string?)null });
    }

    // Submitting only asks whether the attendee exists, so it decrypts none of its data: protected columns that do not decrypt, written with
    // SQL, do not stop the registration.
    [Fact]
    public async Task Post_ForAnAttendeeWhoseDataDoesNotDecrypt_CreatesAPendingRegistrationAsync()
    {
        var attendee = await RegisterAttendeeAsync(_tenant).ConfigureAwait(true);
        var session = await StoreSessionAsync(_tenant).ConfigureAwait(true);
        await _app.SeedAsync(_tenant, Principal.User(UserId.New()), services => services.GetRequiredService<IUnitOfWork>().ExecuteAsync(
            async ct =>
            {
                await services.GetRequiredService<RegistrationsDbContext>().Database.ExecuteSqlAsync(
                    $"""
                    UPDATE attendees SET email_protected = 'yaf1:s.not-a-ciphertext', given_name_protected = 'yaf1:s.not-a-ciphertext',
                        dietary_note_protected = 'yaf1:s.not-a-ciphertext'
                    WHERE id = {attendee.Value}
                    """, ct).ConfigureAwait(true);
                return Result.Success();
            },
            _ct).AsTask()).ConfigureAwait(true);
        using var client = _app.CreateClient().As(_attendee, _tenant);

        using var response = await client.PostAsJsonAsync(Path, new { attendeeId = attendee.Value, sessionId = session.Value }, _ct)
            .ConfigureAwait(true);

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        using var body = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(_ct).ConfigureAwait(true), cancellationToken: _ct)
            .ConfigureAwait(true);
        var stored = await FindAsync(RegistrationId.From(body.RootElement.GetProperty("id").GetGuid())).ConfigureAwait(true);
        stored.Should().BeEquivalentTo(new { AttendeeId = attendee, SessionId = session, Status = RegistrationStatus.Pending });
    }

    [Fact]
    public async Task Post_WithoutThePermission_Is403Async()
    {
        var attendee = await RegisterAttendeeAsync(_tenant).ConfigureAwait(true);
        var session = await StoreSessionAsync(_tenant).ConfigureAwait(true);
        var viewer = UserId.New();
        _app.Auth.User(viewer).InTenant(_tenant).With(Capabilities.Registrations["view"]);
        using var client = _app.CreateClient().As(viewer, _tenant);

        using var response = await client.PostAsJsonAsync(Path, new { attendeeId = attendee.Value, sessionId = session.Value }, _ct)
            .ConfigureAwait(true);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Post_ForAnUnknownAttendee_IsRefusedAsync()
    {
        var session = await StoreSessionAsync(_tenant).ConfigureAwait(true);
        using var client = _app.CreateClient().As(_attendee, _tenant);

        using var response = await client.PostAsJsonAsync(Path, new { attendeeId = Guid.NewGuid(), sessionId = session.Value }, _ct)
            .ConfigureAwait(true);

        (await CodesOfAsync(response).ConfigureAwait(true)).Should().Equal("registrations.registration.unknown_attendee");
    }

    [Fact]
    public async Task Post_ForASessionWithoutASummary_IsRefusedAsync()
    {
        var attendee = await RegisterAttendeeAsync(_tenant).ConfigureAwait(true);
        using var client = _app.CreateClient().As(_attendee, _tenant);

        using var response = await client.PostAsJsonAsync(Path, new { attendeeId = attendee.Value, sessionId = Guid.NewGuid() }, _ct)
            .ConfigureAwait(true);

        (await CodesOfAsync(response).ConfigureAwait(true)).Should().Equal("registrations.registration.unknown_session");
    }

    [Fact]
    public async Task Post_ByAnotherTenant_SeesNeitherAttendeeNorSessionAsync()
    {
        var other = _app.NewTenant();
        var attendee = await RegisterAttendeeAsync(other).ConfigureAwait(true);
        var session = await StoreSessionAsync(other).ConfigureAwait(true);
        using var client = _app.CreateClient().As(_attendee, _tenant);

        using var response = await client.PostAsJsonAsync(Path, new { attendeeId = attendee.Value, sessionId = session.Value }, _ct)
            .ConfigureAwait(true);

        (await CodesOfAsync(response).ConfigureAwait(true))
            .Should().Equal("registrations.registration.unknown_attendee", "registrations.registration.unknown_session");
    }

    // Refused input answers 400 with a problem document; the codes are those of its errors, in order.
    private async Task<IReadOnlyList<string?>> CodesOfAsync(HttpResponseMessage response)
    {
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
        using var problem = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(_ct).ConfigureAwait(true), cancellationToken: _ct)
            .ConfigureAwait(true);
        return [.. problem.RootElement.GetProperty("errors").EnumerateArray().Select(error => error.GetProperty("code").GetString())];
    }

    // Registers the attendee over HTTP as an organiser of the tenant, as the service's own use case does.
    private async Task<AttendeeId> RegisterAttendeeAsync(TenantId tenant)
    {
        var organiser = UserId.New();
        _app.Auth.User(organiser).InTenant(tenant).With(Capabilities.Attendees["manage"]);
        using var client = _app.CreateClient().As(organiser, tenant);
        using var response = await client.PostAsJsonAsync(
            "/api/v1/attendees", new RegisterAttendeeCommand(SyntheticData.Email(1), "Ada", "Lovelace", null), _ct).ConfigureAwait(true);
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await response.Content.ReadFromJsonAsync<RegisterAttendeeResponse>(_ct).ConfigureAwait(true))!.Id;
    }

    // Stores the summary in a scope of its own and saves, as the unit of work of the consumer's command would.
    private async Task<SessionId> StoreSessionAsync(TenantId tenant)
    {
        var summary = new SessionSummary(SessionId.New(), "Event storming", new DateTimeOffset(2027, 3, 4, 9, 0, 0, TimeSpan.Zero), 30);
        await _app.SeedAsync(tenant, Principal.User(UserId.New()), async services =>
        {
            await services.GetRequiredService<ISessionSummaries>().UpsertAsync(summary, _ct).ConfigureAwait(true);
            await services.GetRequiredService<RegistrationsDbContext>().SaveChangesAsync(_ct).ConfigureAwait(true);
        }).ConfigureAwait(true);
        return summary.SessionId;
    }

    private async Task<Registration?> FindAsync(RegistrationId id)
    {
        Registration? found = null;
        await _app.SeedAsync(_tenant, Principal.User(UserId.New()), async services =>
            found = await services.GetRequiredService<IRegistrationRepository>().FindAsync(id, _ct).ConfigureAwait(true)).ConfigureAwait(true);
        return found;
    }
}
