using IntegrationTestApp;
using IntegrationTestApp.Jobs;
using IntegrationTestApp.Notes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Context;
using YAF.Application.Jobs;
using YAF.Application.Telemetry;
using YAF.Core.Ids;
using YAF.Testing.Integration;

namespace Testing.Integration.Tests.Jobs;

// The test app runs background work (15 §3.2; 05 §2; plan 0032, T58): its host starts the job runners and the cron trigger, and its migration
// TestAppBackgroundWork creates the four tables.
public sealed class TestAppJobsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("Category", "Docker")]
    public async Task Host_StartsWithRunnersTriggerAndTheFourTables()
    {
        using var app = await StartAsync().ConfigureAwait(true);
        List<string> tables = [];

        await app.SeedAsync(app.NewTenant(), Principal.User(UserId.New()), async services => tables = await services
            .GetRequiredService<TestAppContext>().Database.SqlQuery<string>(
                $"""
                SELECT concat_ws(' ', c.relname, (SELECT string_agg(p.polname, ',') FROM pg_policy p WHERE p.polrelid = c.oid)) AS "Value"
                FROM pg_class c WHERE c.relname IN ('yaf_jobs', 'yaf_cron_occurrences', 'yaf_process_state', 'yaf_leases')
                """)
            .ToListAsync(Ct).ConfigureAwait(true)).ConfigureAwait(true);

        tables.Should().BeEquivalentTo(["yaf_jobs yaf_tenant", "yaf_cron_occurrences", "yaf_process_state yaf_tenant", "yaf_leases"]);

        // The runners and the trigger log their start once their loops run, which the start of the host does not wait for.
        await Eventually.Async(
            () =>
            {
                var started = app.Logs.GetSnapshot();
                started.Where(record => record.Id.Id == TelemetryCatalog.JobRunnerStarted).Select(record => record.GetStructuredStateValue("Queue"))
                    .Should().BeEquivalentTo("default", "cron", "maintenance");
                started.Should().ContainSingle(record => record.Id.Id == TelemetryCatalog.CronTriggerStarted);
                return Task.CompletedTask;
            },
            TimeSpan.FromSeconds(30),
            Ct).ConfigureAwait(true);
    }

    [Fact]
    [Trait("Category", "Docker")]
    public async Task StoreNoteLater_Scheduled_StoresTheNoteInItsTenant()
    {
        using var app = await StartAsync().ConfigureAwait(true);
        var tenant = app.NewTenant();
        var id = Guid.CreateVersion7();

        await app.SeedAsync(tenant, Principal.User(UserId.New()), async services =>
            await services.GetRequiredService<IJobScheduler>().ScheduleDetachedAsync(new StoreNoteLater(NoteId.From(id)), options: null, Ct).ConfigureAwait(true))
            .ConfigureAwait(true);

        await Eventually.Async(
            () => app.SeedAsync(tenant, Principal.User(UserId.New()), async services =>
                (await services.GetRequiredService<TestAppContext>().Set<NoteData>().Select(note => note.Id).ToListAsync(Ct).ConfigureAwait(true))
                    .Should().Equal(id)),
            TimeSpan.FromSeconds(30),
            Ct).ConfigureAwait(true);
    }

    [Fact]
    public void NoPendingModelChanges()
    {
        using var factory = new TestAppContextFactory();
        using var context = factory.CreateDbContext([]);

        context.Database.HasPendingModelChanges().Should().BeFalse();
    }

    private static async Task<YafWebApplicationFactory<Program, TestAppContext>> StartAsync()
    {
        var app = new YafWebApplicationFactory<Program, TestAppContext>("app");
        await app.InitializeAsync().ConfigureAwait(true);
        return app;
    }
}
