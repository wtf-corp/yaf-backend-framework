using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Context;
using YAF.Application.Telemetry;
using YAF.Core.Ids;
using YAF.Samples.Conference.Catalog.Infrastructure.Persistence;
using YAF.Samples.Conference.Registrations.Infrastructure.Persistence;
using YAF.Testing.Integration;

namespace YAF.Samples.Conference.Messaging.IntegrationTests;

// An organiser cancels a session through Catalog's API, and Registrations cancels its registrations (16 §1.1), on the transport
// CONFERENCE_TEST_TRANSPORT names. Catalog publishes SessionCancelledV1 and SessionCancelledV2 side by side; Registrations takes V2 only
// (16 §3). Outbox and inbox rows are read with SQL in each service's database, under the tenant's row-level security.
[Trait("Category", "Docker")]
public sealed class SessionCancellationAcrossServicesTests : IClassFixture<YafRabbitMqFixture>, IAsyncLifetime
{
    private const string SessionCancelled = "Cancelled registrations.registration.session_cancelled";
    private const string NotOpen = "catalog.session.not_open";
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(30);

    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TwoServices _services;
    private readonly TenantId _tenant;
    private RegistrationFlow _flow = null!;

    public SessionCancellationAcrossServicesTests(YafRabbitMqFixture rabbit)
    {
        _services = new TwoServices(rabbit);
        _tenant = _services.Catalog.NewTenant();
    }

    public async ValueTask InitializeAsync()
    {
        await _services.StartAsync().ConfigureAwait(true);
        _flow = new RegistrationFlow(_services, _tenant);
    }

    public ValueTask DisposeAsync() => _services.DisposeAsync();

    [Fact]
    public async Task CancelledSession_CancelsItsConfirmedRegistrationsAsync()
    {
        var session = await _flow.PublishSessionAsync(capacity: 2, _ct).ConfigureAwait(true);
        var first = await _flow.SubmitAsync(session, _ct).ConfigureAwait(true);
        var second = await _flow.SubmitAsync(session, _ct).ConfigureAwait(true);
        await _flow.WaitForAsync(first, "Confirmed -", _ct).ConfigureAwait(true);
        await _flow.WaitForAsync(second, "Confirmed -", _ct).ConfigureAwait(true);

        await _flow.CancelSessionAsync(session, _ct).ConfigureAwait(true);

        await _flow.WaitForAsync(first, SessionCancelled, _ct).ConfigureAwait(true);
        await _flow.WaitForAsync(second, SessionCancelled, _ct).ConfigureAwait(true);
    }

    // The registration is submitted once the cancellation has cancelled the earlier one, so the fan-out cannot take it; Catalog refuses the
    // seat, and its error code is the reason.
    [Fact]
    public async Task RegistrationAfterTheCancellation_IsRejectedAsync()
    {
        var session = await _flow.PublishSessionAsync(capacity: 2, _ct).ConfigureAwait(true);
        var earlier = await _flow.SubmitAsync(session, _ct).ConfigureAwait(true);
        await _flow.WaitForAsync(earlier, "Confirmed -", _ct).ConfigureAwait(true);
        await _flow.CancelSessionAsync(session, _ct).ConfigureAwait(true);
        await _flow.WaitForAsync(earlier, SessionCancelled, _ct).ConfigureAwait(true);

        var late = await _flow.SubmitAsync(session, _ct).ConfigureAwait(true);

        await _flow.WaitForAsync(late, $"Rejected {NotOpen}", _ct).ConfigureAwait(true);
    }

    // Catalog publishes V1 as it does V2, and nothing parks it; Registrations' inbox holds one cancellation, V2's, under its consumer, and no
    // row with V1's message id. Registrations' host refused no message: its yaf.messaging.dead_lettered, which counts what the runtime refuses
    // (a malformed message, or one a handler calls poison), counted nothing; a message the transport gives up after its retries is not in it.
    // On RabbitMq the broker routes what Registrations is bound to and keeps the message ids; on InMemory the harness carries V2 only, in an
    // envelope of its own.
    [Fact]
    public async Task V1OfTheCancellation_HasNoConsumerAndHarmsNothingAsync()
    {
        var session = await _flow.PublishSessionAsync(capacity: 1, _ct).ConfigureAwait(true);
        var registration = await _flow.SubmitAsync(session, _ct).ConfigureAwait(true);
        await _flow.WaitForAsync(registration, "Confirmed -", _ct).ConfigureAwait(true);

        await _flow.CancelSessionAsync(session, _ct).ConfigureAwait(true);

        await _flow.WaitForAsync(registration, SessionCancelled, _ct).ConfigureAwait(true);
        await Eventually.Async(
            async () => (await CatalogAsync<string>($"""
                    SELECT type || ' ' || (published_at IS NOT NULL) || ' ' || (parked_at IS NULL) AS "Value" FROM yaf_outbox
                    WHERE partition_key = {session.ToString()} AND type LIKE '%session-cancelled%' ORDER BY type
                    """).ConfigureAwait(true))
                .Should().Equal("conference.catalog.session-cancelled.v1 true true", "conference.catalog.session-cancelled.v2 true true"),
            s_timeout,
            _ct).ConfigureAwait(true);
        var v1 = (await CatalogAsync<Guid>($"""
                SELECT id AS "Value" FROM yaf_outbox WHERE partition_key = {session.ToString()} AND type = 'conference.catalog.session-cancelled.v1'
                """).ConfigureAwait(true)).Should().ContainSingle().Subject;

        (await RegistrationsAsync<string>($"SELECT consumer AS \"Value\" FROM yaf_inbox WHERE consumer LIKE '%session-cancellation'")
            .ConfigureAwait(true)).Should().Equal("registrations.session-cancellation");
        (await RegistrationsAsync<string>($"SELECT consumer AS \"Value\" FROM yaf_inbox WHERE message_id = {v1}").ConfigureAwait(true))
            .Should().BeEmpty();
        _services.Registrations.Metrics.GetMeasurements<long>(TelemetryCatalog.MessagingDeadLetteredMetric).Should().BeEmpty();
    }

    // The values the query returns, as the test's tenant reads them in Catalog's database.
    private async Task<IReadOnlyList<T>> CatalogAsync<T>(FormattableString sql)
    {
        IReadOnlyList<T> values = [];
        await _services.Catalog.SeedAsync(_tenant, Principal.User(UserId.New()), async services =>
            values = await services.GetRequiredService<CatalogDbContext>().Database.SqlQuery<T>(sql).ToListAsync(_ct).ConfigureAwait(true))
            .ConfigureAwait(true);
        return values;
    }

    // The values the query returns, as the test's tenant reads them in Registrations' database.
    private async Task<IReadOnlyList<T>> RegistrationsAsync<T>(FormattableString sql)
    {
        IReadOnlyList<T> values = [];
        await _services.Registrations.SeedAsync(_tenant, Principal.User(UserId.New()), async services =>
            values = await services.GetRequiredService<RegistrationsDbContext>().Database.SqlQuery<T>(sql).ToListAsync(_ct).ConfigureAwait(true))
            .ConfigureAwait(true);
        return values;
    }
}
