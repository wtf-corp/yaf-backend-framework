using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Core.Messaging;
using YAF.Samples.Conference.Contracts.Catalog;
using YAF.Samples.Conference.Registrations.Application.Registrations;
using YAF.Samples.Conference.Registrations.Domain.Attendees;
using YAF.Samples.Conference.Registrations.Domain.Registrations;
using YAF.Samples.Conference.Registrations.Infrastructure.Persistence;
using YAF.Testing;

namespace YAF.Samples.Conference.Registrations.Api.IntegrationTests.Registrations;

// The registrations of a cancelled session, on the test host and PostgreSQL (16 §1.1, §3 job fan-out; 07 §1): the test delivers Catalog's
// SessionCancelledV2 as a broker would, with the organiser who cancelled as initiator, and runs the jobs it causes. Rows, jobs and audit are
// read with SQL under the tenant's row-level security; each test acts in a tenant of its own.
[Trait("Category", "Docker")]
[Collection<RegistrationsApiHost>]
public sealed class SessionCancellationTests(RegistrationsApiHost app)
{
    private const string Reason = "registrations.registration.session_cancelled";
    private const string FanOut = "registrations.cancel-registrations-for-session";
    private const string CancelOne = "registrations.cancel-registration-of-cancelled-session";
    private static readonly DateTimeOffset s_cancelledAt = new(2027, 3, 1, 9, 0, 0, TimeSpan.Zero);
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = app.NewTenant();
    private readonly UserId _organiser = UserId.New();

    [Fact]
    public async Task CancelledSession_CancelsItsOpenRegistrationsOneJobEachAsync()
    {
        var session = SessionId.New();
        var pending = await StoreAsync(session).ConfigureAwait(true);
        var confirmed = await StoreAsync(session, confirm: true).ConfigureAwait(true);
        var another = await StoreAsync(session).ConfigureAwait(true);
        var otherSession = await StoreAsync(SessionId.New()).ConfigureAwait(true);

        await CancelAsync(session).ConfigureAwait(true);

        (await RowAsync(pending).ConfigureAwait(true)).Should().Be($"Cancelled {Reason}");
        (await RowAsync(confirmed).ConfigureAwait(true)).Should().Be($"Cancelled {Reason}");
        (await RowAsync(another).ConfigureAwait(true)).Should().Be($"Cancelled {Reason}");
        (await RowAsync(otherSession).ConfigureAwait(true)).Should().Be("Pending -");
        (await JobsAsync(CancelOne).ConfigureAwait(true)).Should().Equal("succeeded", "succeeded", "succeeded");
    }

    [Fact]
    public async Task Event_DeliveredTwice_SchedulesOneFanOutAsync()
    {
        var session = SessionId.New();
        await StoreAsync(session).ConfigureAwait(true);
        await CancelAsync(session).ConfigureAwait(true);
        var first = (await QueryAsync<Guid>($"SELECT message_id AS \"Value\" FROM yaf_inbox").ConfigureAwait(true)).Should().ContainSingle().Subject;

        await app.Messaging.RedeliverAsync(MessageId.From(first), _ct).ConfigureAwait(true);
        await app.Messaging.WaitForIdleAsync(_ct).ConfigureAwait(true);
        await app.Jobs.RunDueAsync(_ct).ConfigureAwait(true);

        (await JobsAsync(FanOut).ConfigureAwait(true)).Should().Equal("succeeded");
        (await JobsAsync(CancelOne).ConfigureAwait(true)).Should().Equal("succeeded");
    }

    // A second fan-out, after the first one's jobs have run and released their deduplication keys, finds no open registration and schedules
    // nothing; two runs while the jobs are still open give the same keys (the handler's tests).
    [Fact]
    public async Task FanOut_RunTwice_SchedulesOneJobPerRegistrationAsync()
    {
        var session = SessionId.New();
        await StoreAsync(session).ConfigureAwait(true);
        await StoreAsync(session).ConfigureAwait(true);
        await CancelAsync(session).ConfigureAwait(true);

        await CancelAsync(session).ConfigureAwait(true);

        (await JobsAsync(FanOut).ConfigureAwait(true)).Should().Equal("succeeded", "succeeded");
        (await JobsAsync(CancelOne).ConfigureAwait(true)).Should().Equal("succeeded", "succeeded");
        (await QueryAsync<int>($"SELECT count(*)::int AS \"Value\" FROM yaf_audit WHERE operation = 'update'").ConfigureAwait(true))
            .Should().Equal(2);
    }

    // The cancellation is stamped and audited with the system principal of the job that cancels one registration as actor and the organiser
    // who cancelled the session as initiator, in the session's tenant: the test reads the rows under that tenant's row-level security.
    [Fact]
    public async Task Jobs_RunInTheSessionsTenantAsTheSystemActorAsync()
    {
        var session = SessionId.New();
        var registration = await StoreAsync(session).ConfigureAwait(true);

        await CancelAsync(session).ConfigureAwait(true);

        (await QueryAsync<Guid>($"SELECT modified_by AS \"Value\" FROM registrations WHERE id = {registration.Value}").ConfigureAwait(true))
            .Should().Equal(_organiser.Value);
        (await QueryAsync<string>(
                $"SELECT actor || ' ' || initiator AS \"Value\" FROM yaf_audit WHERE entity_id = {registration.Value} AND operation = 'update'")
            .ConfigureAwait(true)).Should().Equal($"system:job:{CancelOne} user:{_organiser}");
    }

    [Fact]
    public async Task FanOut_ForASessionWithoutRegistrations_SucceedsAsync()
    {
        await CancelAsync(SessionId.New()).ConfigureAwait(true);

        (await JobsAsync(FanOut).ConfigureAwait(true)).Should().Equal("succeeded");
        (await JobsAsync(CancelOne).ConfigureAwait(true)).Should().BeEmpty();
        app.Jobs.Parked.Should().NotContain(job => job.Tenant == _tenant);
    }

    // The stored payloads, as PostgreSQL returns jsonb: the ids are guid strings in format D. Typed ids in the jobs write the same text, so a
    // job stored before the change is read after it (ADR-0048, follow-up 2).
    [Fact]
    public async Task Jobs_AreStoredAsTheIdsGuidStringsAsync()
    {
        var session = SessionId.New();
        var registration = await StoreAsync(session).ConfigureAwait(true);

        await CancelAsync(session).ConfigureAwait(true);

        (await PayloadsAsync(FanOut).ConfigureAwait(true)).Should().Equal($$"""{"sessionId": "{{session.Value:D}}"}""");
        (await PayloadsAsync(CancelOne).ConfigureAwait(true)).Should().Equal($$"""{"registrationId": "{{registration.Value:D}}"}""");
    }

    // Delivers the cancellation as the broker would, with the organiser as initiator, and runs the jobs it causes.
    private async Task CancelAsync(SessionId session)
    {
        var cancelled = new SessionCancelledV2(session.Value, s_cancelledAt);
        await app.Messaging.DeliverAsync(cancelled, _tenant, new PrincipalRef(PrincipalKind.User, _organiser), ct: _ct).ConfigureAwait(true);
        await app.Messaging.WaitForIdleAsync(_ct).ConfigureAwait(true);
        await app.Jobs.RunDueAsync(_ct).ConfigureAwait(true);
    }

    // Submits a registration as a user and stores it, confirmed if asked, saving as the unit of work of SubmitRegistration would.
    private async Task<RegistrationId> StoreAsync(SessionId session, bool confirm = false)
    {
        var registration = Registration.Submit(RegistrationId.New(), AttendeeId.New(), session).ShouldSucceed();
        if (confirm)
        {
            registration.Confirm().ShouldSucceed();
        }

        await app.SeedAsync(_tenant, Principal.User(UserId.New()), async services =>
        {
            await services.GetRequiredService<IRegistrationRepository>().AddAsync(registration, _ct).ConfigureAwait(true);
            await services.GetRequiredService<RegistrationsDbContext>().SaveChangesAsync(_ct).ConfigureAwait(true);
        }).ConfigureAwait(true);
        return registration.Id;
    }

    // The stored status and reason ('-' when none).
    private async Task<string> RowAsync(RegistrationId id) =>
        (await QueryAsync<string>($"SELECT status || ' ' || coalesce(reason, '-') AS \"Value\" FROM registrations WHERE id = {id.Value}")
            .ConfigureAwait(true)).Should().ContainSingle().Subject;

    // The statuses of the tenant's jobs of the name.
    private Task<IReadOnlyList<string>> JobsAsync(string name) =>
        QueryAsync<string>($"SELECT status AS \"Value\" FROM yaf_jobs WHERE name = {name} ORDER BY created_at");

    // The text of the payloads of the tenant's jobs of the name.
    private Task<IReadOnlyList<string>> PayloadsAsync(string name) =>
        QueryAsync<string>($"SELECT payload::text AS \"Value\" FROM yaf_jobs WHERE name = {name} ORDER BY created_at");

    // The values the query returns, as the test's tenant reads them with SQL under row-level security.
    private async Task<IReadOnlyList<T>> QueryAsync<T>(FormattableString sql)
    {
        IReadOnlyList<T> values = [];
        await app.SeedAsync(_tenant, Principal.User(UserId.New()), async services =>
            values = await services.GetRequiredService<RegistrationsDbContext>().Database.SqlQuery<T>(sql).ToListAsync(_ct).ConfigureAwait(true))
            .ConfigureAwait(true);
        return values;
    }
}
