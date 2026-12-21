using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Samples.Conference.Registrations.Application.Registrations;
using YAF.Samples.Conference.Registrations.Domain.Attendees;
using YAF.Samples.Conference.Registrations.Domain.Registrations;
using YAF.Samples.Conference.Registrations.Infrastructure.Persistence;
using YAF.Testing;

namespace YAF.Samples.Conference.Registrations.Api.IntegrationTests.Persistence;

// The repository stores a registration in the database Registrations' migrator set up (05 §3, §9), as the runtime role under the tenant's
// row-level security, and a new scope reads it back. The test saves the context as the unit of work does; the repository never saves.
[Trait("Category", "Docker")]
[Collection<RegistrationsApiHost>]
public sealed class RegistrationRepositoryTests(RegistrationsApiHost app)
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = app.NewTenant();
    private readonly Principal _organiser = Principal.User(UserId.New());

    [Fact]
    public async Task AddedRegistration_IsStoredAndRestoredWithItsStatusAsync()
    {
        var registration = Registration.Submit(RegistrationId.New(), AttendeeId.New(), SessionId.New()).ShouldSucceed();
        registration.Reject("catalog.session.seat_limit_reached").ShouldSucceed();
        await StoreAsync(registration).ConfigureAwait(true);
        Registration? found = null;

        await app.SeedAsync(_tenant, _organiser, async services =>
            found = await services.GetRequiredService<IRegistrationRepository>().FindAsync(registration.Id, _ct).ConfigureAwait(true))
            .ConfigureAwait(true);

        found.Should().BeEquivalentTo(new
        {
            registration.Id,
            registration.AttendeeId,
            registration.SessionId,
            Status = RegistrationStatus.Rejected,
            Reason = "catalog.session.seat_limit_reached",
        });
    }

    // The fan-out after a cancelled session lists the pending and confirmed registrations of that session, not the settled ones and not
    // those of another session.
    [Fact]
    public async Task OpenRegistrationsOfASession_AreListedForTheFanOutAsync()
    {
        var session = SessionId.New();
        var pending = Submit(session);
        var confirmed = Submit(session);
        confirmed.Confirm().ShouldSucceed();
        var cancelled = Submit(session);
        cancelled.Cancel("registrations.registration.timed_out").ShouldSucceed();
        var rejected = Submit(session);
        rejected.Reject("catalog.session.seat_limit_reached").ShouldSucceed();
        var ofAnotherSession = Submit(SessionId.New());
        await StoreAsync(pending, confirmed, cancelled, rejected, ofAnotherSession).ConfigureAwait(true);
        IReadOnlyList<RegistrationId> open = [];

        await app.SeedAsync(_tenant, _organiser, async services =>
            open = await services.GetRequiredService<IRegistrationRepository>()
                .ListOpenOfSessionAsync(session, null, 10, _ct).ConfigureAwait(true))
            .ConfigureAwait(true);

        open.Should().BeEquivalentTo([pending.Id, confirmed.Id]);
    }

    // The fan-out reads the open registrations in pages, each after the last id of the one before; the ids are compared in the database.
    [Fact]
    public async Task OpenRegistrations_ArePagedAfterAnIdAsync()
    {
        var session = SessionId.New();
        Registration[] stored = [Submit(session), Submit(session), Submit(session), Submit(session), Submit(session)];
        await StoreAsync(stored).ConfigureAwait(true);
        List<IReadOnlyList<RegistrationId>> pages = [];

        await app.SeedAsync(_tenant, _organiser, async services =>
        {
            var repository = services.GetRequiredService<IRegistrationRepository>();
            RegistrationId? after = null;
            IReadOnlyList<RegistrationId> page;
            do
            {
                page = await repository.ListOpenOfSessionAsync(session, after, 2, _ct).ConfigureAwait(true);
                pages.Add(page);
                after = page.Count > 0 ? page[^1] : after;
            }
            while (page.Count == 2);
        }).ConfigureAwait(true);

        pages.Select(page => page.Count).Should().Equal(2, 2, 1);
        pages.SelectMany(page => page).Should().Equal(stored.Select(registration => registration.Id).OrderBy(id => id.Value));
    }

    private static Registration Submit(SessionId session) =>
        Registration.Submit(RegistrationId.New(), AttendeeId.New(), session).ShouldSucceed();

    private Task StoreAsync(params Registration[] registrations) =>
        app.SeedAsync(_tenant, _organiser, async services =>
        {
            var repository = services.GetRequiredService<IRegistrationRepository>();
            foreach (var registration in registrations)
            {
                await repository.AddAsync(registration, _ct).ConfigureAwait(true);
            }

            await services.GetRequiredService<RegistrationsDbContext>().SaveChangesAsync(_ct).ConfigureAwait(true);
        });
}
