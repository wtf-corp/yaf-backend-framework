using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Context;
using YAF.Application.Telemetry;
using YAF.Core.Ids;
using YAF.Samples.Conference.Catalog.Application.Authorization;
using YAF.Samples.Conference.Catalog.Application.Sessions.CreateSession;
using YAF.Samples.Conference.Registrations.Application.Sessions;
using YAF.Samples.Conference.Registrations.Domain.Registrations;
using YAF.Samples.Conference.Registrations.Infrastructure.Persistence;
using YAF.Testing.Integration;
using YAF.Testing.Integration.Auth;

namespace YAF.Samples.Conference.Messaging.IntegrationTests;

// A session an organiser publishes through Catalog's API reaches Registrations' summary of it (16 §1.1, §3; 18 §2 row M7), and a second
// delivery of that message changes the summary once (06 §8 inbox), on the transport CONFERENCE_TEST_TRANSPORT names (06 §8 item 6; plan
// 0028, T21). The summaries are read with SQL in Registrations' database, as the runtime role under the tenant's row-level security.
[Trait("Category", "Docker")]
public sealed class SessionSummaryAcrossServicesTests : IClassFixture<YafRabbitMqFixture>, IAsyncLifetime
{
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(30);

    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TwoServices _services;
    private readonly TenantId _tenant;
    private readonly UserId _organiser = UserId.New();

    public SessionSummaryAcrossServicesTests(YafRabbitMqFixture rabbit)
    {
        _services = new TwoServices(rabbit);
        _tenant = _services.Catalog.NewTenant();
    }

    public async ValueTask InitializeAsync()
    {
        await _services.StartAsync().ConfigureAwait(true);
        _services.Catalog.Auth.User(_organiser).InTenant(_tenant).With(Capabilities.Sessions.All);
    }

    public ValueTask DisposeAsync() => _services.DisposeAsync();

    [Fact]
    public async Task PublishedSession_ReachesTheSummaryOfRegistrationsAsync()
    {
        var session = await PublishSessionAsync("Domain modelling").ConfigureAwait(true);

        await _services.CarryAsync(_tenant, _ct).ConfigureAwait(true);

        await Eventually.Async(async () => (await TitlesAsync(session).ConfigureAwait(true)).Should().Equal("Domain modelling"), s_timeout, _ct)
            .ConfigureAwait(true);
    }

    // The summary is renamed in Registrations between the two deliveries, so handling the message again would show.
    [Fact]
    public async Task PublishedTwice_SummaryChangesOnceAsync()
    {
        var session = await PublishSessionAsync("Domain modelling").ConfigureAwait(true);
        await _services.CarryAsync(_tenant, _ct).ConfigureAwait(true);
        await Eventually.Async(async () => (await TitlesAsync(session).ConfigureAwait(true)).Should().ContainSingle(), s_timeout, _ct)
            .ConfigureAwait(true);
        await RenameSummaryAsync(session, "Domain modelling, renamed").ConfigureAwait(true);

        await _services.DeliverAgainAsync(_tenant, _ct).ConfigureAwait(true);

        await Eventually.Async(
            () => Task.FromResult(_services.Registrations.Metrics.GetMeasurements<long>(TelemetryCatalog.InboxDuplicatesMetric).Should().ContainSingle()),
            s_timeout,
            _ct).ConfigureAwait(true);
        (await TitlesAsync(session).ConfigureAwait(true)).Should().Equal("Domain modelling, renamed");
    }

    // Creates a session through Catalog's API as the organiser in the test's tenant, publishes it, and returns its id.
    private async Task<Guid> PublishSessionAsync(string title)
    {
        using var client = _services.Catalog.CreateClient().As(_organiser, _tenant);
        using var created = await client.PostAsJsonAsync("/api/v1/sessions", new CreateSessionCommand(title, 30, "talk", 0m, "EUR"), _ct)
            .ConfigureAwait(true);
        var session = (await created.Content.ReadFromJsonAsync<CreateSessionResponse>(_ct).ConfigureAwait(true))!.Id;
        using var published = await client.PostAsync(new Uri($"/api/v1/sessions/{session}/publish", UriKind.Relative), null, _ct)
            .ConfigureAwait(true);
        published.StatusCode.Should().Be(HttpStatusCode.NoContent);
        return session.Value;
    }

    private Task<List<string>> TitlesAsync(Guid session) =>
        RegistrationsAsync(db => db.Database.SqlQuery<string>($"SELECT title AS \"Value\" FROM session_summaries WHERE session_id = {session}")
            .ToListAsync(_ct));

    // Renames the summary through Registrations' own port and saves, as the unit of work of a command would.
    private Task RenameSummaryAsync(Guid session, string title) =>
        _services.Registrations.SeedAsync(_tenant, Principal.User(_organiser), async services =>
        {
            await services.GetRequiredService<ISessionSummaries>().UpsertAsync(new SessionSummary(SessionId.From(session), title, null, 30), _ct)
                .ConfigureAwait(true);
            await services.GetRequiredService<RegistrationsDbContext>().SaveChangesAsync(_ct).ConfigureAwait(true);
        });

    // Runs the work in a scope of Registrations in the test's tenant and returns its result.
    private async Task<T> RegistrationsAsync<T>(Func<RegistrationsDbContext, Task<T>> work)
    {
        T result = default!;
        await _services.Registrations.SeedAsync(_tenant, Principal.User(_organiser), async services =>
            result = await work(services.GetRequiredService<RegistrationsDbContext>()).ConfigureAwait(true)).ConfigureAwait(true);
        return result;
    }
}
