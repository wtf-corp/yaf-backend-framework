using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Application.UnitOfWork;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Samples.Conference.Registrations.Application.Registrations;
using YAF.Samples.Conference.Registrations.Application.Registrations.Settle;
using YAF.Samples.Conference.Registrations.Domain.Attendees;
using YAF.Samples.Conference.Registrations.Domain.Registrations;
using YAF.Samples.Conference.Registrations.Infrastructure.Persistence;
using YAF.Testing;

namespace YAF.Samples.Conference.Registrations.Api.IntegrationTests.Registrations;

// Settling a registration from the service, on PostgreSQL (16 §1.1, §3; 04 §9): the three [SystemOnly] commands, sent as the system principal
// a process manager's command runs as, that of the job yaf.process.send, in a tenant of the test's own. Rows, stamps and audit are read with
// SQL under the tenant's row-level security. They name the system with no initiator: no public entry point of the test host sends a command as
// the system for a user; the process manager's tests do (T22).
[Trait("Category", "Docker")]
[Collection<RegistrationsApiHost>]
public sealed class SettleRegistrationTests(RegistrationsApiHost app)
{
    private const string Actor = "job:yaf.process.send";
    private static readonly Guid s_system = Guid.Empty;
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = app.NewTenant();

    private static Principal SystemActor => Principal.System(Actor);

    [Fact]
    public async Task Confirm_SentByTheService_ConfirmsAndRecordsTheBusinessEventAsync()
    {
        var registration = await StoreAsync().ConfigureAwait(true);

        var result = await SendAsync(new ConfirmRegistrationCommand(registration.Id)).ConfigureAwait(true);

        result.ShouldSucceed();
        (await RowAsync(registration.Id).ConfigureAwait(true)).Should().Be($"Confirmed - {s_system}");
        (await QueryAsync<string>(
                $"SELECT code || ' ' || actor || ' ' || coalesce(initiator, '-') || ' ' || data::text AS \"Value\" FROM yaf_business_events WHERE subject_id = {registration.Id.Value}")
            .ConfigureAwait(true)).Should().Equal($"registration.confirmed system:{Actor} - {{}}");
        (await AuditAsync(registration.Id).ConfigureAwait(true)).Should().Equal($"update system:{Actor} -");
    }

    [Fact]
    public async Task Confirm_SentByAUser_IsRefusedAsSystemOnlyAsync()
    {
        var registration = await StoreAsync().ConfigureAwait(true);

        var result = await SendAsync(new ConfirmRegistrationCommand(registration.Id), Principal.User(UserId.New())).ConfigureAwait(true);

        result.ShouldFailWith(AuthorizationErrors.SystemOnly);
        (await AuditAsync(registration.Id).ConfigureAwait(true)).Should().BeEmpty();
    }

    [Fact]
    public async Task Reject_KeepsTheReasonAsync()
    {
        var registration = await StoreAsync().ConfigureAwait(true);

        var result = await SendAsync(new RejectRegistrationCommand(registration.Id, "catalog.session.seat_limit_exceeded")).ConfigureAwait(true);

        result.ShouldSucceed();
        (await RowAsync(registration.Id).ConfigureAwait(true)).Should().Be($"Rejected catalog.session.seat_limit_exceeded {s_system}");
        (await EventCountAsync(registration.Id).ConfigureAwait(true)).Should().Be(0);
    }

    [Fact]
    public async Task Cancel_OfAConfirmedRegistration_CancelsAsync()
    {
        var registration = await StoreAsync().ConfigureAwait(true);
        (await SendAsync(new ConfirmRegistrationCommand(registration.Id)).ConfigureAwait(true)).ShouldSucceed();

        var result = await SendAsync(new CancelRegistrationCommand(registration.Id, "registrations.registration.timed_out"))
            .ConfigureAwait(true);

        result.ShouldSucceed();
        (await RowAsync(registration.Id).ConfigureAwait(true)).Should().Be($"Cancelled registrations.registration.timed_out {s_system}");
    }

    [Fact]
    public async Task Settle_OfARegistrationThatIsNoLongerPending_SucceedsAndChangesNothingAsync()
    {
        var registration = await StoreAsync().ConfigureAwait(true);
        (await SendAsync(new RejectRegistrationCommand(registration.Id, "catalog.session.seat_limit_exceeded")).ConfigureAwait(true))
            .ShouldSucceed();

        var confirmed = await SendAsync(new ConfirmRegistrationCommand(registration.Id)).ConfigureAwait(true);
        var rejected = await SendAsync(new RejectRegistrationCommand(registration.Id, "catalog.session.not_open")).ConfigureAwait(true);
        var cancelled = await SendAsync(new CancelRegistrationCommand(registration.Id, "registrations.registration.timed_out")).ConfigureAwait(true);

        new[] { confirmed, rejected, cancelled }.Should().OnlyContain(result => result.IsSuccess);
        (await RowAsync(registration.Id).ConfigureAwait(true)).Should().Be($"Rejected catalog.session.seat_limit_exceeded {s_system}");
        (await AuditAsync(registration.Id).ConfigureAwait(true)).Should().ContainSingle();
        (await EventCountAsync(registration.Id).ConfigureAwait(true)).Should().Be(0);
    }

    // A unit of work that confirms and then fails: the confirmation and its business event roll back together.
    [Fact]
    public async Task Confirm_RolledBack_RecordsNoEventAsync()
    {
        var registration = await StoreAsync().ConfigureAwait(true);
        Result? result = null;

        await app.SeedAsync(_tenant, SystemActor, async services => result = await services.GetRequiredService<IUnitOfWork>().ExecuteAsync(
                async ct =>
                {
                    (await services.GetRequiredService<IDispatcher>().SendAsync(new ConfirmRegistrationCommand(registration.Id), ct)
                        .ConfigureAwait(true)).ShouldSucceed();
                    return Result.Failure(Registration.Errors.NotFound.ToError());
                },
                _ct).ConfigureAwait(true))
            .ConfigureAwait(true);

        result!.Value.ShouldFailWith(Registration.Errors.NotFound);
        (await RowAsync(registration.Id).ConfigureAwait(true)).Should().StartWith("Pending - ").And.NotEndWith(s_system.ToString());
        (await EventCountAsync(registration.Id).ConfigureAwait(true)).Should().Be(0);
    }

    private Task<Result> SendAsync(ICommand<Result> command) => SendAsync(command, SystemActor);

    private async Task<Result> SendAsync(ICommand<Result> command, Principal actor)
    {
        Result? result = null;
        await app.SeedAsync(_tenant, actor, async services =>
            result = await services.GetRequiredService<IDispatcher>().SendAsync(command, _ct).ConfigureAwait(true)).ConfigureAwait(true);
        return result!.Value;
    }

    // Submits a registration as a user and stores it, saving as the unit of work of SubmitRegistration would.
    private async Task<Registration> StoreAsync()
    {
        var registration = Registration.Submit(RegistrationId.New(), AttendeeId.New(), SessionId.New()).ShouldSucceed();
        await app.SeedAsync(_tenant, Principal.User(UserId.New()), async services =>
        {
            await services.GetRequiredService<IRegistrationRepository>().AddAsync(registration, _ct).ConfigureAwait(true);
            await services.GetRequiredService<RegistrationsDbContext>().SaveChangesAsync(_ct).ConfigureAwait(true);
        }).ConfigureAwait(true);
        return registration;
    }

    // The stored status, reason ('-' when none) and last modifier.
    private async Task<string> RowAsync(RegistrationId id) =>
        (await QueryAsync<string>(
                $"SELECT status || ' ' || coalesce(reason, '-') || ' ' || modified_by::text AS \"Value\" FROM registrations WHERE id = {id.Value}")
            .ConfigureAwait(true)).Should().ContainSingle().Subject;

    // The audit rows of the registration's changes after it was stored: operation, actor and initiator ('-' when none).
    private Task<IReadOnlyList<string>> AuditAsync(RegistrationId id) =>
        QueryAsync<string>(
            $"SELECT operation || ' ' || actor || ' ' || coalesce(initiator, '-') AS \"Value\" FROM yaf_audit WHERE entity_id = {id.Value} AND operation <> 'insert'");

    private async Task<int> EventCountAsync(RegistrationId id) =>
        (await QueryAsync<int>($"SELECT count(*)::int AS \"Value\" FROM yaf_business_events WHERE subject_id = {id.Value}").ConfigureAwait(true))
            .Should().ContainSingle().Subject;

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
