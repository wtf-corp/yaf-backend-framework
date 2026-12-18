using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Samples.Conference.Registrations.Application.Authorization;
using YAF.Samples.Conference.Registrations.Application.Registrations;
using YAF.Samples.Conference.Registrations.Domain.Attendees;
using YAF.Samples.Conference.Registrations.Domain.Registrations;
using YAF.Samples.Conference.Registrations.Infrastructure.Persistence;
using YAF.Testing;
using YAF.Testing.Integration.Auth;

namespace YAF.Samples.Conference.Registrations.Api.IntegrationTests.Registrations;

// Reading a registration over HTTP, on PostgreSQL (16 §3, §5; 08 §1–3). Each test stores a submitted registration in a tenant of its own, as
// the unit of work of SubmitRegistration would, then reads it as a new user of that tenant who may view registrations and nothing else.
[Trait("Category", "Docker")]
[Collection<RegistrationsApiHost>]
public sealed class GetRegistrationTests
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly RegistrationsApiHost _app;
    private readonly TenantId _tenant;
    private readonly UserId _viewer = UserId.New();

    public GetRegistrationTests(RegistrationsApiHost app)
    {
        _app = app;
        _tenant = _app.NewTenant();
        _app.Auth.User(_viewer).InTenant(_tenant).With(Capabilities.Registrations["view"]);
    }

    // The body holds the ids as bare guid strings, the status by name and the reason, and nothing else: no personal data.
    [Fact]
    public async Task Get_ReturnsTheStatusOfASubmittedRegistrationAsync()
    {
        var registration = await StoreAsync(_tenant).ConfigureAwait(true);
        using var client = _app.CreateClient().As(_viewer, _tenant);

        using var response = await client.GetAsync(PathOf(registration.Id), _ct).ConfigureAwait(true);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var body = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(_ct).ConfigureAwait(true), cancellationToken: _ct)
            .ConfigureAwait(true);
        body.RootElement.EnumerateObject().Select(property => property.Name).Should().Equal("id", "attendeeId", "sessionId", "status", "reason");
        body.RootElement.GetProperty("id").GetString().Should().Be(registration.Id.Value.ToString());
        body.RootElement.GetProperty("attendeeId").GetString().Should().Be(registration.AttendeeId.Value.ToString());
        body.RootElement.GetProperty("sessionId").GetString().Should().Be(registration.SessionId.Value.ToString());
        body.RootElement.GetProperty("status").GetString().Should().Be("Pending");
        body.RootElement.GetProperty("reason").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task Get_WithoutThePermission_Is403Async()
    {
        var registration = await StoreAsync(_tenant).ConfigureAwait(true);
        var submitter = UserId.New();
        _app.Auth.User(submitter).InTenant(_tenant).With(Capabilities.Registrations["submit"]);
        using var client = _app.CreateClient().As(submitter, _tenant);

        using var response = await client.GetAsync(PathOf(registration.Id), _ct).ConfigureAwait(true);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Get_OfAnotherTenantsRegistration_Is404Async()
    {
        var registration = await StoreAsync(_app.NewTenant()).ConfigureAwait(true);
        using var client = _app.CreateClient().As(_viewer, _tenant);

        using var response = await client.GetAsync(PathOf(registration.Id), _ct).ConfigureAwait(true);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
        using var problem = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(_ct).ConfigureAwait(true), cancellationToken: _ct)
            .ConfigureAwait(true);
        problem.RootElement.GetProperty("code").GetString().Should().Be("registrations.registration.not_found");
    }

    private static Uri PathOf(RegistrationId id) => new($"/api/v1/registrations/{id}", UriKind.Relative);

    // Submits a registration and stores it in a scope of its own, saving as the unit of work would.
    private async Task<Registration> StoreAsync(TenantId tenant)
    {
        var registration = Registration.Submit(RegistrationId.New(), AttendeeId.New(), SessionId.New()).ShouldSucceed();
        await _app.SeedAsync(tenant, Principal.User(UserId.New()), async services =>
        {
            await services.GetRequiredService<IRegistrationRepository>().AddAsync(registration, _ct).ConfigureAwait(true);
            await services.GetRequiredService<RegistrationsDbContext>().SaveChangesAsync(_ct).ConfigureAwait(true);
        }).ConfigureAwait(true);
        return registration;
    }
}
