using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using YAF.Application.Context;
using YAF.Application.Telemetry;
using YAF.Core.Ids;
using YAF.Core.Messaging;
using YAF.Infrastructure.Jobs;
using YAF.Samples.Conference.Contracts.Catalog;
using YAF.Samples.Conference.Contracts.Registrations;
using YAF.Samples.Conference.Registrations.Application.Attendees.RegisterAttendee;
using YAF.Samples.Conference.Registrations.Application.Authorization;
using YAF.Samples.Conference.Registrations.Application.Registrations.SubmitRegistration;
using YAF.Samples.Conference.Registrations.Application.Sessions;
using YAF.Samples.Conference.Registrations.Domain.Attendees;
using YAF.Samples.Conference.Registrations.Domain.Registrations;
using YAF.Samples.Conference.Registrations.Infrastructure.Persistence;
using YAF.Testing;
using YAF.Testing.Integration;
using YAF.Testing.Integration.Auth;

namespace YAF.Samples.Conference.Registrations.Api.IntegrationTests.Registrations;

// RegistrationProcess on the test host, on PostgreSQL (16 §1.1, §3; 04 §9): a registration submitted over HTTP starts it, the test delivers
// Catalog's answers as a broker would, with the submitter as initiator, and moves the collection's clock for the timeout. The commands the
// process sends run as jobs, which the test runs. Rows are read with SQL under the tenant's row-level security; each test acts in a tenant
// of its own.
[Trait("Category", "Docker")]
[Collection<RegistrationsApiHost>]
public sealed class RegistrationProcessTests
{
    private const string Process = "registrations.registration-process";

    // The system principal of the job that dispatches a command a process sent.
    private const string SystemActor = "system:job:yaf.process.send";
    private const string SeatLimitExceeded = "catalog.session.seat_limit_exceeded";
    private static readonly TimeSpan s_reservationTime = TimeSpan.FromMinutes(10);
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly RegistrationsApiHost _app;
    private readonly TenantId _tenant;
    private readonly UserId _submitter = UserId.New();

    public RegistrationProcessTests(RegistrationsApiHost app)
    {
        _app = app;
        _tenant = _app.NewTenant();
        _app.Auth.User(_submitter).InTenant(_tenant).With(Capabilities.Registrations["submit"]);
    }

    [Fact]
    public async Task Submit_PublishesTheSeatRequestWithTheSessionAsKeyAndRequestsTheTimeoutAsync()
    {
        var session = await StoreSessionAsync().ConfigureAwait(true);
        var attendee = await RegisterAttendeeAsync().ConfigureAwait(true);

        var registration = await SubmitAsync(attendee, session).ConfigureAwait(true);

        Requested(registration).Should().Equal(new ReserveSeatRequestedV1(session.Value, registration.Value));
        (await QueryAsync<string>($"SELECT type || ' ' || partition_key AS \"Value\" FROM yaf_outbox").ConfigureAwait(true))
            .Should().Equal($"conference.registrations.reserve-seat-requested.v1 {session}");
        (await QueryAsync<DateTimeOffset>($"SELECT not_before AS \"Value\" FROM yaf_jobs WHERE name = 'yaf.process.timeout' AND status = 'pending'")
            .ConfigureAwait(true)).Should().Equal(_app.Clock.Now + s_reservationTime);
        (await ProcessAsync().ConfigureAwait(true)).Should().Be($"{Process} {registration} active {registration} {session}");
    }

    [Fact]
    public async Task SeatReserved_ConfirmsAndCompletesAsync()
    {
        var (registration, session) = await SubmittedAsync().ConfigureAwait(true);

        await AnswerAsync(new SeatReservedV1(session.Value, registration.Value)).ConfigureAwait(true);

        (await RowAsync(registration).ConfigureAwait(true)).Should().Be("Confirmed -");
        (await ProcessStatusAsync().ConfigureAwait(true)).Should().Be("completed");
    }

    [Fact]
    public async Task SeatRejected_RejectsWithTheReasonAsync()
    {
        var (registration, session) = await SubmittedAsync().ConfigureAwait(true);

        await AnswerAsync(new SeatReservationRejectedV1(session.Value, registration.Value, SeatLimitExceeded)).ConfigureAwait(true);

        (await RowAsync(registration).ConfigureAwait(true)).Should().Be($"Rejected {SeatLimitExceeded}");
        (await ProcessStatusAsync().ConfigureAwait(true)).Should().Be("completed");
    }

    // Not a second too early: the registration is still pending just before the timeout is due.
    [Fact]
    public async Task NoAnswerForTenMinutes_CancelsAndPublishesTheReleaseAsync()
    {
        var (registration, session) = await SubmittedAsync().ConfigureAwait(true);
        _app.Clock.Advance(s_reservationTime - TimeSpan.FromSeconds(1));
        await _app.Jobs.RunDueAsync(_ct).ConfigureAwait(true);
        var beforeTheTimeout = await RowAsync(registration).ConfigureAwait(true);

        await RunDueAfterAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(true);

        beforeTheTimeout.Should().Be("Pending -");
        (await RowAsync(registration).ConfigureAwait(true)).Should().Be("Cancelled registrations.registration.timed_out");
        Released(registration).Should().Equal(new ReleaseSeatRequestedV1(session.Value, registration.Value));
        (await QueryAsync<string>($"SELECT type || ' ' || partition_key AS \"Value\" FROM yaf_outbox ORDER BY created_at, type")
            .ConfigureAwait(true)).Should().Equal(
                $"conference.registrations.reserve-seat-requested.v1 {session}",
                $"conference.registrations.release-seat-requested.v1 {session}");
        (await ProcessStatusAsync().ConfigureAwait(true)).Should().Be("completed");
    }

    // The seat Catalog reports is the one the release frees; the process has ended and acknowledges the answer.
    [Fact]
    public async Task AnswerAfterTheTimeout_IsIgnoredAsync()
    {
        var (registration, session) = await SubmittedAsync().ConfigureAwait(true);
        await RunDueAfterAsync(s_reservationTime).ConfigureAwait(true);

        await AnswerAsync(new SeatReservedV1(session.Value, registration.Value)).ConfigureAwait(true);

        (await RowAsync(registration).ConfigureAwait(true)).Should().Be("Cancelled registrations.registration.timed_out");
        (await QueryAsync<int>($"SELECT count(*)::int AS \"Value\" FROM yaf_business_events").ConfigureAwait(true)).Should().Equal(0);
        _app.Logs.GetSnapshot().Should().ContainSingle(record => record.Id.Id == TelemetryCatalog.ProcessMessageIgnored
            && record.GetStructuredStateValue("MessageType") == nameof(SeatReservedV1)
            && record.Scopes.OfType<IReadOnlyList<KeyValuePair<string, object?>>>()
                .Any(scope => scope.Contains(new KeyValuePair<string, object?>("yaf.tenant_id", _tenant.ToString()))));
        _app.Messaging.DeadLetters.Should().NotContain(letter => letter.TenantId == _tenant);
    }

    [Fact]
    public async Task AnswerDeliveredTwice_ConfirmsOnceAsync()
    {
        var (registration, session) = await SubmittedAsync().ConfigureAwait(true);
        await AnswerAsync(new SeatReservedV1(session.Value, registration.Value)).ConfigureAwait(true);
        var first = (await QueryAsync<Guid>($"SELECT message_id AS \"Value\" FROM yaf_inbox").ConfigureAwait(true)).Should().ContainSingle().Subject;

        await _app.Messaging.RedeliverAsync(MessageId.From(first), _ct).ConfigureAwait(true);
        await _app.Messaging.WaitForIdleAsync(_ct).ConfigureAwait(true);
        await _app.Jobs.RunDueAsync(_ct).ConfigureAwait(true);

        (await RowAsync(registration).ConfigureAwait(true)).Should().Be("Confirmed -");
        (await QueryAsync<int>($"SELECT count(*)::int AS \"Value\" FROM yaf_jobs WHERE name = 'yaf.process.send'").ConfigureAwait(true))
            .Should().Equal(1);
        (await QueryAsync<int>($"SELECT count(*)::int AS \"Value\" FROM yaf_business_events").ConfigureAwait(true)).Should().Equal(1);
    }

    [Fact]
    public async Task TimeoutAfterTheAnswer_ChangesNothingAsync()
    {
        var (registration, session) = await SubmittedAsync().ConfigureAwait(true);
        await AnswerAsync(new SeatReservedV1(session.Value, registration.Value)).ConfigureAwait(true);
        var answered = await ProcessAsync().ConfigureAwait(true);

        await RunDueAfterAsync(s_reservationTime).ConfigureAwait(true);

        (await RowAsync(registration).ConfigureAwait(true)).Should().Be("Confirmed -");
        (await ProcessAsync().ConfigureAwait(true)).Should().Be(answered);
        Released(registration).Should().BeEmpty();
        (await QueryAsync<string>($"SELECT status AS \"Value\" FROM yaf_jobs WHERE name = 'yaf.process.timeout'").ConfigureAwait(true))
            .Should().Equal("succeeded");
    }

    [Fact]
    public async Task RefusedSubmit_StartsNoProcessAsync()
    {
        var attendee = await RegisterAttendeeAsync().ConfigureAwait(true);
        using var client = _app.CreateClient().As(_submitter, _tenant);

        using var response = await client.PostAsJsonAsync(
            "/api/v1/registrations", new { attendeeId = attendee.Value, sessionId = Guid.NewGuid() }, _ct).ConfigureAwait(true);
        await _app.Messaging.WaitForIdleAsync(_ct).ConfigureAwait(true);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await QueryAsync<int>($"SELECT count(*)::int AS \"Value\" FROM yaf_process_state").ConfigureAwait(true)).Should().Equal(0);
        (await QueryAsync<int>($"SELECT count(*)::int AS \"Value\" FROM yaf_jobs").ConfigureAwait(true)).Should().Equal(0);
        (await QueryAsync<int>($"SELECT count(*)::int AS \"Value\" FROM yaf_outbox").ConfigureAwait(true)).Should().Equal(0);
    }

    // The confirmation is stamped, audited and recorded with the system principal of the job that sends the process's command as actor and
    // the submitter as initiator.
    [Fact]
    public async Task Process_RunsAsTheSystemActorWithTheSubmitterAsInitiatorAsync()
    {
        var (registration, session) = await SubmittedAsync().ConfigureAwait(true);

        await AnswerAsync(new SeatReservedV1(session.Value, registration.Value)).ConfigureAwait(true);

        (await QueryAsync<Guid>($"SELECT modified_by AS \"Value\" FROM registrations WHERE id = {registration.Value}").ConfigureAwait(true))
            .Should().Equal(_submitter.Value);
        (await QueryAsync<string>(
                $"SELECT actor || ' ' || initiator AS \"Value\" FROM yaf_audit WHERE entity_id = {registration.Value} AND operation = 'update'")
            .ConfigureAwait(true)).Should().Equal($"{SystemActor} user:{_submitter}");
        (await QueryAsync<string>($"SELECT actor || ' ' || initiator AS \"Value\" FROM yaf_business_events").ConfigureAwait(true))
            .Should().Equal($"{SystemActor} user:{_submitter}");
    }

    // A registration submitted over HTTP, its seat request published.
    private async Task<(RegistrationId Registration, SessionId Session)> SubmittedAsync()
    {
        var session = await StoreSessionAsync().ConfigureAwait(true);
        var attendee = await RegisterAttendeeAsync().ConfigureAwait(true);
        return (await SubmitAsync(attendee, session).ConfigureAwait(true), session);
    }

    private async Task<RegistrationId> SubmitAsync(AttendeeId attendee, SessionId session)
    {
        using var client = _app.CreateClient().As(_submitter, _tenant);
        using var response = await client.PostAsJsonAsync(
            "/api/v1/registrations", new { attendeeId = attendee.Value, sessionId = session.Value }, _ct).ConfigureAwait(true);
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        await _app.Messaging.WaitForIdleAsync(_ct).ConfigureAwait(true);
        return (await response.Content.ReadFromJsonAsync<SubmitRegistrationResponse>(_ct).ConfigureAwait(true))!.Id;
    }

    // Delivers Catalog's answer as the broker would, with the submitter as initiator, and runs the command the process sends.
    private async Task AnswerAsync<T>(T answer)
        where T : IIntegrationEvent
    {
        await _app.Messaging.DeliverAsync(answer, _tenant, new PrincipalRef(PrincipalKind.User, _submitter), ct: _ct).ConfigureAwait(true);
        await _app.Messaging.WaitForIdleAsync(_ct).ConfigureAwait(true);
        await _app.Jobs.RunDueAsync(_ct).ConfigureAwait(true);
    }

    // Moves the collection's clock and runs what is due, then publishes. As SessionReminderTests does in Catalog, the clock then moves on by
    // poll intervals until readiness is healthy again, so the tests after this one find the host as this one found it.
    private async Task RunDueAfterAsync(TimeSpan delay)
    {
        _app.Clock.Advance(delay);
        await _app.Jobs.RunDueAsync(_ct).ConfigureAwait(true);
        await _app.Messaging.WaitForIdleAsync(_ct).ConfigureAwait(true);
        var poll = _app.Services.GetRequiredService<IOptions<JobsOptions>>().Value.PollInterval;
        await Eventually.Async(
            async () =>
            {
                _app.Clock.Advance(poll);
                await _app.Jobs.RunDueAsync(_ct).ConfigureAwait(true);
                using var client = _app.CreateClient();
                (await client.GetStringAsync(new Uri("/health/ready", UriKind.Relative), _ct).ConfigureAwait(true)).Should().Be("Healthy");
            },
            TimeSpan.FromSeconds(30),
            _ct).ConfigureAwait(true);
    }

    private IReadOnlyList<ReserveSeatRequestedV1> Requested(RegistrationId registration) =>
        [.. _app.Messaging.Published<ReserveSeatRequestedV1>().Where(request => request.RegistrationId == registration.Value)];

    private IReadOnlyList<ReleaseSeatRequestedV1> Released(RegistrationId registration) =>
        [.. _app.Messaging.Published<ReleaseSeatRequestedV1>().Where(request => request.RegistrationId == registration.Value)];

    // Registers the attendee over HTTP as an organiser of the tenant.
    private async Task<AttendeeId> RegisterAttendeeAsync()
    {
        var organiser = UserId.New();
        _app.Auth.User(organiser).InTenant(_tenant).With(Capabilities.Attendees["manage"]);
        using var client = _app.CreateClient().As(organiser, _tenant);
        using var response = await client.PostAsJsonAsync(
            "/api/v1/attendees", new RegisterAttendeeCommand(SyntheticData.Email(1), "Ada", "Lovelace", null), _ct).ConfigureAwait(true);
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await response.Content.ReadFromJsonAsync<RegisterAttendeeResponse>(_ct).ConfigureAwait(true))!.Id;
    }

    // Stores the summary of a published session, as the consumer of SessionPublishedV1 would.
    private async Task<SessionId> StoreSessionAsync()
    {
        var summary = new SessionSummary(SessionId.New(), "Event storming", new DateTimeOffset(2027, 3, 4, 9, 0, 0, TimeSpan.Zero), 30);
        await _app.SeedAsync(_tenant, Principal.User(UserId.New()), async services =>
        {
            await services.GetRequiredService<ISessionSummaries>().UpsertAsync(summary, _ct).ConfigureAwait(true);
            await services.GetRequiredService<RegistrationsDbContext>().SaveChangesAsync(_ct).ConfigureAwait(true);
        }).ConfigureAwait(true);
        return summary.SessionId;
    }

    // The stored status and reason ('-' when none).
    private async Task<string> RowAsync(RegistrationId id) =>
        (await QueryAsync<string>($"SELECT status || ' ' || coalesce(reason, '-') AS \"Value\" FROM registrations WHERE id = {id.Value}")
            .ConfigureAwait(true)).Should().ContainSingle().Subject;

    // The tenant's one process: its type, key, status, version and the two ids of its state.
    private async Task<string> ProcessAsync() =>
        (await QueryAsync<string>(
                $"SELECT process_type || ' ' || correlation_key || ' ' || status || ' ' || (data->>'registrationId') || ' ' || (data->>'sessionId') AS \"Value\" FROM yaf_process_state")
            .ConfigureAwait(true)).Should().ContainSingle().Subject;

    private async Task<string> ProcessStatusAsync() =>
        (await QueryAsync<string>($"SELECT status AS \"Value\" FROM yaf_process_state").ConfigureAwait(true)).Should().ContainSingle().Subject;

    // The values the query returns, as the test's tenant reads them with SQL under row-level security.
    private async Task<IReadOnlyList<T>> QueryAsync<T>(FormattableString sql)
    {
        IReadOnlyList<T> values = [];
        await _app.SeedAsync(_tenant, Principal.User(UserId.New()), async services =>
            values = await services.GetRequiredService<RegistrationsDbContext>().Database.SqlQuery<T>(sql).ToListAsync(_ct).ConfigureAwait(true))
            .ConfigureAwait(true);
        return values;
    }
}
