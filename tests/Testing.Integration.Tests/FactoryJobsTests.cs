using IntegrationTestApp;
using IntegrationTestApp.Jobs;
using IntegrationTestApp.Notes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Testing.Integration.Tests.Security;
using YAF.Application;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Application.Jobs;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Infrastructure.Jobs;
using YAF.Persistence.EfCore.Jobs;
using YAF.Testing.Integration;

namespace Testing.Integration.Tests;

// factory.Jobs and factory.Cron over the test app, whose jobs store notes (15 §3.2, amendment of 2026-12-15; plan 0032, T59). The host's own
// runners take a due job too, perhaps before the call, so the tests assert what the jobs did, not how many the call counted; the counts are
// proved by JobsTestHooksTests. Each Docker test starts a factory of its own.
public sealed class FactoryJobsTests
{
    private const string StoreNote = "testapp.store-note-later";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("Category", "Docker")]
    public async Task RunDueAsync_RunsAJobACommandScheduled()
    {
        using var app = await StartAsync().ConfigureAwait(true);
        var tenant = app.NewTenant();
        var id = Guid.CreateVersion7();

        await ScheduleAsync(app, tenant, id).ConfigureAwait(true);
        await app.Jobs.RunDueAsync(Ct).ConfigureAwait(true);

        // Read at once: the job has ended when the call returns, whoever claimed it.
        (await NotesAsync(app, tenant).ConfigureAwait(true)).Should().Equal(id);
    }

    #region factory-jobs
    [Fact]
    [Trait("Category", "Docker")]
    public async Task RunDueAsync_AfterTheClockAdvanced_RunsADelayedJob()
    {
        using var app = await StartAsync().ConfigureAwait(true);
        var tenant = app.NewTenant();
        var id = Guid.CreateVersion7();
        await ScheduleAsync(app, tenant, id, new JobOptions(NotBefore: app.Clock.Now.AddHours(1))).ConfigureAwait(true);

        await app.Jobs.RunDueAsync(Ct).ConfigureAwait(true);
        var whileNotDue = await NotesAsync(app, tenant).ConfigureAwait(true);
        app.Clock.Advance(TimeSpan.FromHours(1));
        await app.Jobs.RunDueAsync(Ct).ConfigureAwait(true);

        whileNotDue.Should().BeEmpty();
        (await NotesAsync(app, tenant).ConfigureAwait(true)).Should().Equal(id);
    }
    #endregion

    // The jobs are delayed, so no runner takes them; they are of two tenants, beside a pending job of another type.
    [Fact]
    [Trait("Category", "Docker")]
    public async Task Scheduled_ListsThePendingJobsOfAType()
    {
        using var app = await StartAsync().ConfigureAwait(true);
        var (first, second) = (app.NewTenant(), app.NewTenant());
        var later = app.Clock.Now.AddHours(1);
        await ScheduleAsync(app, first, Guid.CreateVersion7(), new JobOptions(later)).ConfigureAwait(true);
        await ScheduleAsync(app, second, Guid.CreateVersion7(), new JobOptions(later)).ConfigureAwait(true);
        await AddJobOfAnotherTypeAsync(app, first, later).ConfigureAwait(true);

        var scheduled = app.Jobs.Scheduled<StoreNoteLater>();

        scheduled.Select(job => (job.Tenant, job.Name, job.Status, job.NotBefore)).Should().BeEquivalentTo(
            [((TenantId?)first, StoreNote, JobStatus.Pending, later), (second, StoreNote, JobStatus.Pending, later)]);
        app.Jobs.Parked.Should().BeEmpty();
    }

    [Fact]
    public void Scheduled_OfATypeTheHostHasNoHandlerOf_Throws()
    {
        using var host = JobsHost();

        var scheduled = () => JobsOperations.For(host.Services).Scheduled<StoreNoteLater>();

        scheduled.Should().Throw<InvalidOperationException>().WithMessage($"*{typeof(StoreNoteLater).FullName}*AddHandlersFrom*");
    }

    // The second job stores a note that exists, which fails on the key; with one attempt it is parked.
    [Fact]
    [Trait("Category", "Docker")]
    public async Task Parked_ListsParkedJobs()
    {
        using var app = await StartAsync().ConfigureAwait(true);
        var tenant = app.NewTenant();
        var id = Guid.CreateVersion7();
        await ScheduleAsync(app, tenant, id).ConfigureAwait(true);
        await app.Jobs.RunDueAsync(Ct).ConfigureAwait(true);

        await ScheduleAsync(app, tenant, id, new JobOptions(MaxAttempts: 1)).ConfigureAwait(true);
        await app.Jobs.RunDueAsync(Ct).ConfigureAwait(true);

        app.Jobs.Parked.Select(job => (job.Tenant, job.Name, job.Status, job.Attempts)).Should()
            .Equal((tenant, StoreNote, JobStatus.Parked, 1));
        app.Jobs.Scheduled<StoreNoteLater>().Should().BeEmpty();
    }

    // CountNotes schedules a StoreNoteLater in each tenant that has notes, so each of them has one more note when the call returns.
    #region factory-cron
    [Fact]
    [Trait("Category", "Docker")]
    public async Task TriggerAsync_RunsACronJobAndTheJobsItFansOut()
    {
        using var app = await StartAsync().ConfigureAwait(true);
        var (first, second, empty) = (app.NewTenant(), app.NewTenant(), app.NewTenant());
        await ScheduleAsync(app, first, Guid.CreateVersion7()).ConfigureAwait(true);
        await ScheduleAsync(app, second, Guid.CreateVersion7()).ConfigureAwait(true);
        await app.Jobs.RunDueAsync(Ct).ConfigureAwait(true);

        await app.Cron.TriggerAsync(CountNotes.Name, Ct).ConfigureAwait(true);

        (await NotesAsync(app, first).ConfigureAwait(true)).Should().HaveCount(2);
        (await NotesAsync(app, second).ConfigureAwait(true)).Should().HaveCount(2);
        (await NotesAsync(app, empty).ConfigureAwait(true)).Should().BeEmpty();
    }
    #endregion

    [Fact]
    public async Task TriggerAsync_OfAnUnknownName_Throws()
    {
        using var host = JobsHost();

        var trigger = () => CronOperations.For(host.Services).TriggerAsync("testapp.unknown", Ct);

        (await trigger.Should().ThrowAsync<InvalidOperationException>().ConfigureAwait(true)).WithMessage("*testapp.unknown*");
    }

    [Fact]
    public void HostWithoutJobs_ThrowsNamingAddYafJobs()
    {
        using var host = Host.CreateApplicationBuilder().Build();

        var jobs = () => JobsOperations.For(host.Services);
        var cron = () => CronOperations.For(host.Services);

        jobs.Should().Throw<InvalidOperationException>().WithMessage("*AddYafJobs*");
        cron.Should().Throw<InvalidOperationException>().WithMessage("*AddYafJobs*");
    }

    private static async Task<App> StartAsync()
    {
        var app = new App();
        await app.InitializeAsync().ConfigureAwait(true);
        return app;
    }

    // Sends the command that schedules the job, as a user of the tenant.
    private static Task ScheduleAsync(App app, TenantId tenant, Guid note, JobOptions? options = null) =>
        app.SeedAsync(tenant, Principal.User(UserId.New()), async services =>
            (await services.GetRequiredService<IDispatcher>().SendAsync(new StoreLaterHandler.Command(note, options), Ct).ConfigureAwait(true))
                .IsSuccess.Should().BeTrue());

    private static Task AddJobOfAnotherTypeAsync(App app, TenantId tenant, DateTimeOffset notBefore) =>
        app.SeedAsync(tenant, Principal.User(UserId.New()), async services =>
        {
            var db = services.GetRequiredService<TestAppContext>();
            db.Add(new JobRow
            {
                Id = Guid.CreateVersion7(), Tenant = tenant.Value, Name = "testapp.other", Queue = "default", MaxAttempts = 1, NotBefore = notBefore,
                CreatedAt = notBefore,
            });
            await db.SaveChangesAsync(Ct).ConfigureAwait(true);
        });

    private static async Task<List<Guid>> NotesAsync(App app, TenantId tenant)
    {
        List<Guid> notes = [];
        await app.SeedAsync(tenant, Principal.User(UserId.New()), async services =>
            notes = await services.GetRequiredService<TestAppContext>().Set<NoteData>().Select(note => note.Id).ToListAsync(Ct).ConfigureAwait(true))
            .ConfigureAwait(true);
        return notes;
    }

    // A host that calls AddYafJobs with no handler and no store, built and never started.
    private static IHost JobsHost()
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
        builder.Services.AddSingleton(TimeProvider.System);
        builder.AddYafJobs(_ => { });
        return builder.Build();
    }

    // The test app has no command that schedules a job, so this factory adds the one of this file to its pipeline, with the other handlers of this
    // assembly: those of TestAppInputGuard need their store.
    private sealed class App() : YafWebApplicationFactory<Program, TestAppContext>("app")
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services => services
                .AddSingleton(new TestAppInputGuard.TextStore())
                .AddYafApplication(app => app.AddHandlersFrom<FactoryJobsTests>()));
        }
    }

    internal sealed class StoreLaterHandler(IJobScheduler jobs) : IRequestHandler<StoreLaterHandler.Command, Result>
    {
        public ValueTask<Result> HandleAsync(Command request, CancellationToken ct)
        {
            jobs.Schedule(new StoreNoteLater(NoteId.From(request.NoteId)), request.Options);
            return ValueTask.FromResult(Result.Success());
        }

        [UserScoped]
        internal sealed record Command(Guid NoteId, JobOptions? Options) : ICommand<Result>;
    }
}
