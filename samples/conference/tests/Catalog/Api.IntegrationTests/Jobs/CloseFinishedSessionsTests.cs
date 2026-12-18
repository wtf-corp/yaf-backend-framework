using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Domain.ValueObjects;
using YAF.Infrastructure.Jobs;
using YAF.Samples.Conference.Catalog.Application.Sessions;
using YAF.Samples.Conference.Catalog.Domain.Sessions;
using YAF.Samples.Conference.Catalog.Infrastructure.Persistence;
using YAF.Testing;
using YAF.Testing.Integration;

namespace YAF.Samples.Conference.Catalog.Api.IntegrationTests.Jobs;

// The cron job catalog.close-finished-sessions with its tenant fan-out (16 §3; 07 §3): it lists the tenants with finished sessions inside a
// cross-tenant elevation and schedules catalog.close-finished-sessions-of-tenant in each, which closes that tenant's finished sessions as the
// service's system principal. A trigger reaches every tenant of the collection's host, so each test asserts on tenants of its own. The test
// of the default schedule moves the collection's clock and leaves readiness healthy, as SessionReminderTests does.
[Trait("Category", "Docker")]
[Collection<CatalogApiHost>]
public sealed class CloseFinishedSessionsTests(CatalogApiHost app)
{
    private const string CronJob = "catalog.close-finished-sessions";
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Trigger_ClosesTheFinishedSessionsOfEachTenantInThatTenantAsync()
    {
        var (first, second) = (app.NewTenant(), app.NewTenant());
        var (firstFinished, firstRunning) = (await StoreAsync(first, TimeSpan.FromHours(-1)).ConfigureAwait(true),
            await StoreAsync(first, TimeSpan.FromHours(1)).ConfigureAwait(true));
        var (secondFinished, secondRunning) = (await StoreAsync(second, TimeSpan.FromHours(-1)).ConfigureAwait(true),
            await StoreAsync(second, TimeSpan.FromHours(1)).ConfigureAwait(true));

        await app.Cron.TriggerAsync(CronJob, _ct).ConfigureAwait(true);

        (await StatusesAsync(first, firstFinished, firstRunning).ConfigureAwait(true)).Should().Equal(SessionStatus.Closed, SessionStatus.Published);
        (await StatusesAsync(second, secondFinished, secondRunning).ConfigureAwait(true)).Should().Equal(SessionStatus.Closed, SessionStatus.Published);
        (await ClosedByAsync(first, firstFinished).ConfigureAwait(true)).Should().Equal($"system:job:catalog.close-finished-sessions-of-tenant {first}");
        (await ClosedByAsync(second, secondFinished).ConfigureAwait(true)).Should().Equal($"system:job:catalog.close-finished-sessions-of-tenant {second}");
    }

    // The cron job's read, as the cron job's actor in a tenant without sessions: other tenants' finished sessions appear inside the elevation only.
    [Fact]
    public async Task CronJob_OutsideItsElevation_SeesNoSessionAsync()
    {
        var owner = app.NewTenant();
        await StoreAsync(owner, TimeSpan.FromHours(-1)).ConfigureAwait(true);
        IReadOnlyList<TenantId> outside = [], inside = [];

        await app.SeedAsync(app.NewTenant(), Principal.System($"cron:{CronJob}"), async services =>
        {
            var sessions = services.GetRequiredService<ISessionReadModel>();
            outside = await sessions.ListTenantsWithFinishedSessionsAsync(app.Clock.Now, 0, int.MaxValue, _ct).ConfigureAwait(true);
            var everyTenant = await services.GetRequiredService<ITenantElevation>().CrossTenantAsync("test: the cron job's read", _ct)
                .ConfigureAwait(true);
            await using (everyTenant.ConfigureAwait(true))
            {
                inside = await sessions.ListTenantsWithFinishedSessionsAsync(app.Clock.Now, 0, int.MaxValue, _ct).ConfigureAwait(true);
            }
        }).ConfigureAwait(true);

        outside.Should().BeEmpty();
        inside.Should().Contain(owner);
    }

    // Moves the clock to the next quarter of an hour, which the default schedule names, and waits for the trigger to record that occurrence.
    [Fact]
    public async Task Host_StartsWithTheDefaultScheduleAsync()
    {
        var quarter = NextQuarter(app.Clock.Now);

        app.Clock.SetNow(quarter);

        await Eventually.Async(
            async () => (await OccurrencesAsync().ConfigureAwait(true)).Should().Contain(quarter),
            TimeSpan.FromSeconds(30),
            _ct).ConfigureAwait(true);
        await LeaveReadinessHealthyAsync().ConfigureAwait(true);
    }

    private static DateTimeOffset NextQuarter(DateTimeOffset now)
    {
        var quarter = TimeSpan.FromMinutes(15).Ticks;
        return new DateTimeOffset((now.UtcTicks / quarter + 1) * quarter, TimeSpan.Zero);
    }

    // The runners measure their queues once per poll interval of the clock, and readiness reports the last measurement, which a jump of the
    // clock leaves behind. So the clock moves on by poll intervals until readiness is healthy again.
    private async Task LeaveReadinessHealthyAsync()
    {
        var poll = app.Services.GetRequiredService<IOptions<JobsOptions>>().Value.PollInterval;
        await Eventually.Async(
            async () =>
            {
                app.Clock.Advance(poll);
                await app.Jobs.RunDueAsync(_ct).ConfigureAwait(true);
                using var client = app.CreateClient();
                (await client.GetStringAsync(new Uri("/health/ready", UriKind.Relative), _ct).ConfigureAwait(true)).Should().Be("Healthy");
            },
            TimeSpan.FromSeconds(30),
            _ct).ConfigureAwait(true);
    }

    // A published session of the tenant that ends endsIn from the clock's time, an hour after it starts.
    private async Task<SessionId> StoreAsync(TenantId tenant, TimeSpan endsIn)
    {
        var end = app.Clock.Now + endsIn;
        var session = Session.Create(
                SessionId.New(), "Closing", 30, SessionFormat.Talk, new Money(0m, Currency.FromCode("EUR").ShouldSucceed()),
                Period.Create(end.AddHours(-1), end).ShouldSucceed())
            .ShouldSucceed();
        session.Publish().ShouldSucceed();
        await app.SeedAsync(tenant, Principal.User(UserId.New()), async services =>
        {
            await services.GetRequiredService<ISessionRepository>().AddAsync(session, _ct).ConfigureAwait(true);
            await services.GetRequiredService<CatalogDbContext>().SaveChangesAsync(_ct).ConfigureAwait(true);
        }).ConfigureAwait(true);
        return session.Id;
    }

    private async Task<IReadOnlyList<SessionStatus>> StatusesAsync(TenantId tenant, params SessionId[] ids)
    {
        var statuses = new List<SessionStatus>();
        await app.SeedAsync(tenant, Principal.User(UserId.New()), async services =>
        {
            var sessions = services.GetRequiredService<ISessionRepository>();
            foreach (var id in ids)
            {
                statuses.Add((await sessions.FindAsync(id, _ct).ConfigureAwait(true))!.Status);
            }
        }).ConfigureAwait(true);
        return statuses;
    }

    // The actor and the tenant of the audited updates of the session, as its tenant reads them under row-level security.
    private Task<IReadOnlyList<string>> ClosedByAsync(TenantId tenant, SessionId session) =>
        QueryAsync<string>(tenant, $"""
            SELECT actor || ' ' || tenant_id::text AS "Value" FROM yaf_audit
            WHERE entity = 'Session.IMemento' AND entity_id = {session.Value} AND operation = 'update'
            """);

    private Task<IReadOnlyList<DateTimeOffset>> OccurrencesAsync() =>
        QueryAsync<DateTimeOffset>(app.NewTenant(), $"""
            SELECT scheduled_for AS "Value" FROM yaf_cron_occurrences WHERE job_name = {CronJob} AND status = 'triggered'
            """);

    private async Task<IReadOnlyList<T>> QueryAsync<T>(TenantId tenant, FormattableString sql)
    {
        IReadOnlyList<T> values = [];
        await app.SeedAsync(tenant, Principal.User(UserId.New()), async services =>
            values = await services.GetRequiredService<CatalogDbContext>().Database.SqlQuery<T>(sql).ToListAsync(_ct).ConfigureAwait(true))
            .ConfigureAwait(true);
        return values;
    }
}
