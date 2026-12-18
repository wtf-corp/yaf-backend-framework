using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Samples.Conference.Registrations.Application.Authorization;
using YAF.Samples.Conference.Registrations.Application.Sessions;
using YAF.Samples.Conference.Registrations.Domain.Registrations;
using YAF.Samples.Conference.Registrations.Infrastructure.Persistence;
using YAF.Testing.Integration.Auth;

namespace YAF.Samples.Conference.Registrations.Api.IntegrationTests.Sessions;

// The session summary endpoint over HTTP, on PostgreSQL (plan 0028, T29; 08 §1–3). Each test stores a summary for its own tenant as the
// consumer's unit of work would, then reads it as a new user of that tenant, with a token of the test issuer (15 §3.2).
[Trait("Category", "Docker")]
[Collection<RegistrationsApiHost>]
public sealed class SessionSummaryEndpointsTests
{
    private static readonly DateTimeOffset s_start = new(2027, 3, 4, 9, 0, 0, TimeSpan.Zero);
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly RegistrationsApiHost _app;
    private readonly TenantId _tenant;
    private readonly UserId _viewer = UserId.New();

    public SessionSummaryEndpointsTests(RegistrationsApiHost app)
    {
        _app = app;
        _tenant = _app.NewTenant();
        _app.Auth.User(_viewer).InTenant(_tenant).With(Capabilities.Sessions["view"]);
    }

    [Fact]
    public async Task Get_KnownSession_ReturnsItsSummaryAsync()
    {
        var summary = new SessionSummary(SessionId.New(), "Event storming", s_start, 30);
        await StoreAsync(_tenant, summary).ConfigureAwait(true);
        using var client = _app.CreateClient().As(_viewer, _tenant);

        var read = await client.GetFromJsonAsync<SessionSummary>(PathOf(summary.SessionId), _ct).ConfigureAwait(true);

        read.Should().Be(summary);
    }

    [Fact]
    public async Task Get_Unknown_Is404ProblemAsync()
    {
        using var client = _app.CreateClient().As(_viewer, _tenant);

        using var response = await client.GetAsync(PathOf(SessionId.New()), _ct).ConfigureAwait(true);

        await ShouldBeNotFoundAsync(response).ConfigureAwait(true);
    }

    [Fact]
    public async Task Get_OtherTenantsSummary_Is404Async()
    {
        var summary = new SessionSummary(SessionId.New(), "Event storming", s_start, 30);
        await StoreAsync(_app.NewTenant(), summary).ConfigureAwait(true);
        using var client = _app.CreateClient().As(_viewer, _tenant);

        using var response = await client.GetAsync(PathOf(summary.SessionId), _ct).ConfigureAwait(true);

        await ShouldBeNotFoundAsync(response).ConfigureAwait(true);
    }

    [Fact]
    public async Task Get_WithoutThePermission_Is403Async()
    {
        var summary = new SessionSummary(SessionId.New(), "Event storming", s_start, 30);
        await StoreAsync(_tenant, summary).ConfigureAwait(true);
        var attendeeViewer = UserId.New();
        _app.Auth.User(attendeeViewer).InTenant(_tenant).With(Capabilities.Attendees["view"]);
        using var client = _app.CreateClient().As(attendeeViewer, _tenant);

        using var response = await client.GetAsync(PathOf(summary.SessionId), _ct).ConfigureAwait(true);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    private static Uri PathOf(SessionId id) => new($"/api/v1/session-summaries/{id}", UriKind.Relative);

    private async Task ShouldBeNotFoundAsync(HttpResponseMessage response)
    {
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
        using var problem = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(_ct).ConfigureAwait(true), cancellationToken: _ct)
            .ConfigureAwait(true);
        problem.RootElement.GetProperty("code").GetString().Should().Be("registrations.session_summary.not_found");
    }

    // Stores the summary in a scope of its own and saves, as the unit of work of the consumer's command would.
    private Task StoreAsync(TenantId tenant, SessionSummary summary) =>
        _app.SeedAsync(tenant, Principal.User(UserId.New()), async services =>
        {
            await services.GetRequiredService<ISessionSummaries>().UpsertAsync(summary, _ct).ConfigureAwait(true);
            await services.GetRequiredService<RegistrationsDbContext>().SaveChangesAsync(_ct).ConfigureAwait(true);
        });
}
