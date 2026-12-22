using System.Collections.Concurrent;
using System.Data.Common;
using System.Text.Json.Serialization;
using IntegrationTestApp;
using IntegrationTestApp.Jobs;
using IntegrationTestApp.Notes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Testing.Integration.Tests.Security;
using YAF.Application;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Application.Jobs;
using YAF.Application.Registration;
using YAF.Application.Security;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Infrastructure.Health;
using YAF.Infrastructure.Jobs;
using YAF.Testing.Integration;

namespace Testing.Integration.Tests.Jobs;

// The acceptance of jobs on running hosts (07 §5 items 1 and 2; 09 §8; 12 §6; plan 0032, T61). The host's own runners take a due job too,
// perhaps before RunDueAsync does, so the tests assert effects and rows, not the returned count. The clock stands still unless a test moves
// it: a runner then claims only at its start, at a commit of its own host and in RunDueAsync. Each test starts a factory of its own.
[Trait("Category", "Docker")]
public sealed class JobsAcceptanceTests
{
    // A limit for waits that end at a signal; reached only when a test fails.
    private static readonly TimeSpan s_limit = TimeSpan.FromSeconds(60);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // The job would be due in an hour, so no runner could have taken it from the list.
    [Fact]
    public async Task CommandThatFails_SchedulesNothing()
    {
        using var app = await StartAsync().ConfigureAwait(true);
        var command = new ScheduleHandler.Command(new StoreNoteLater(NoteId.New()), new JobOptions(app.Clock.Now.AddHours(1)), Fails: true);

        var (result, _) = await SendAsync(app, app.NewTenant(), command).ConfigureAwait(true);

        result.IsSuccess.Should().BeFalse();
        app.Jobs.Scheduled<StoreNoteLater>().Should().BeEmpty();
    }

    [Fact]
    public async Task Handler_HasTheTenantAndCorrelationIdOfTheRequest()
    {
        using var app = await StartAsync().ConfigureAwait(true);
        var tenant = app.NewTenant();

        var (_, request) = await SendAsync(app, tenant, new ScheduleHandler.Command(new RecordRunLaterHandler.RecordRunLater(Held: false))).ConfigureAwait(true);
        await app.Jobs.RunDueAsync(Ct).ConfigureAwait(true);

        var run = app.Runs.All.Should().ContainSingle().Which;
        run.Tenant.Should().Be(tenant);
        run.Request.Should().Be(request);
    }

    // Both are scheduled for later, so the first is pending when the second comes.
    [Fact]
    public async Task DeduplicationKey_SuppressesTheDuplicate()
    {
        using var app = await StartAsync().ConfigureAwait(true);
        var tenant = app.NewTenant();
        var (first, duplicate) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        var options = new JobOptions(app.Clock.Now.AddSeconds(1), DeduplicationKey: "note");

        await SendAsync(app, tenant, new ScheduleHandler.Command(new StoreNoteLater(NoteId.From(first)), options)).ConfigureAwait(true);
        var (second, _) = await SendAsync(app, tenant, new ScheduleHandler.Command(new StoreNoteLater(NoteId.From(duplicate)), options)).ConfigureAwait(true);
        app.Clock.Advance(TimeSpan.FromSeconds(1));
        await app.Jobs.RunDueAsync(Ct).ConfigureAwait(true);

        second.IsSuccess.Should().BeTrue();
        (await NotesAsync(app, tenant).ConfigureAwait(true)).Should().Equal(first);
    }

    // The first host's handler is held, so the job runs for as long as the second host claims. Once it has ended it is completed, so the second
    // host does not take it when the claim would have expired either.
    [Fact]
    public async Task TwoHosts_NeverRunOneJobAtTheSameTime()
    {
        using var app = await StartAsync().ConfigureAwait(true);
        await SendAsync(app, app.NewTenant(), new ScheduleHandler.Command(new RecordRunLaterHandler.RecordRunLater(Held: true))).ConfigureAwait(true);
        await app.Runs.Started.WaitAsync(s_limit, Ct).ConfigureAwait(true);
        using var other = OtherHostOf(app);
        var jobs = JobsOperations.For(other.Services);

        await jobs.RunDueAsync(Ct).WaitAsync(s_limit, Ct).ConfigureAwait(true);
        var whileTheFirstRan = app.Runs.All;
        app.Runs.Release();
        await app.Jobs.RunDueAsync(Ct).WaitAsync(s_limit, Ct).ConfigureAwait(true);
        app.Clock.Advance(ClaimDuration(app) + TimeSpan.FromSeconds(1));
        await jobs.RunDueAsync(Ct).WaitAsync(s_limit, Ct).ConfigureAwait(true);

        whileTheFirstRan.Select(run => run.Attempt).Should().Equal(1);
        app.Runs.All.Select(run => run.Attempt).Should().Equal(1);
    }

    // A host that stops releases its claims, so this one loses its database first: like a killed process it leaves the row claimed.
    // Its container may be disposed once it has stopped, so nothing is resolved from app.Services after that.
    [Fact]
    public async Task JobOfAStoppedHost_IsRunByTheOtherAfterTheClaimExpired()
    {
        using var app = await StartAsync().ConfigureAwait(true);
        await SendAsync(app, app.NewTenant(), new ScheduleHandler.Command(new RecordRunLaterHandler.RecordRunLater(Held: true))).ConfigureAwait(true);
        await app.Runs.Started.WaitAsync(s_limit, Ct).ConfigureAwait(true);
        using var other = OtherHostOf(app);
        var jobs = JobsOperations.For(other.Services);
        var claimDuration = ClaimDuration(app);

        app.Services.GetRequiredService<DatabaseConnection>().Lose();
        await app.Services.GetRequiredService<IHost>().StopAsync(new CancellationToken(canceled: true)).WaitAsync(s_limit, Ct).ConfigureAwait(true);
        app.Clock.Advance(claimDuration);
        await jobs.RunDueAsync(Ct).WaitAsync(s_limit, Ct).ConfigureAwait(true);
        var whileClaimed = app.Runs.All;
        app.Clock.Advance(TimeSpan.FromSeconds(1));
        await jobs.RunDueAsync(Ct).WaitAsync(s_limit, Ct).ConfigureAwait(true);

        whileClaimed.Select(run => run.Attempt).Should().Equal(1);
        app.Runs.All.Select(run => run.Attempt).Should().Equal(1, 2);
    }

    // The backoff is a random time of at most 1 s after the first failure and 2 s after the second. It may be zero, and then the next attempt
    // follows at once, so the test does not assert the number of attempts before the limit.
    [Fact]
    public async Task FailingJob_BacksOffAndIsParkedAtItsLimit()
    {
        using var app = await StartAsync().ConfigureAwait(true);
        var longest = TimeSpan.FromSeconds(2);
        await SendAsync(app, app.NewTenant(), new ScheduleHandler.Command(new FailNoteLater(), new JobOptions(MaxAttempts: 3))).ConfigureAwait(true);

        await app.Jobs.RunDueAsync(Ct).ConfigureAwait(true);
        var backedOff = app.Jobs.Scheduled<FailNoteLater>();
        var failedAt = app.Clock.Now;
        app.Clock.Advance(longest);
        await app.Jobs.RunDueAsync(Ct).ConfigureAwait(true);
        app.Clock.Advance(longest);
        await app.Jobs.RunDueAsync(Ct).ConfigureAwait(true);

        backedOff.Should().ContainSingle().Which.NotBefore.Should().BeAfter(failedAt).And.BeOnOrBefore(failedAt + longest);
        app.Jobs.Parked.Select(job => (job.Name, job.Attempts)).Should().Equal(("testapp.fail-note-later", 3));
        app.Jobs.Scheduled<FailNoteLater>().Should().BeEmpty();
    }

    // Readiness reports what the runner measured last, which it does once every poll interval.
    [Fact]
    public async Task ParkedJob_DegradesReadinessAndRecordsJobsParked()
    {
        using var app = await StartAsync().ConfigureAwait(true);
        var tenant = app.NewTenant();
        var before = await ReadinessAsync(app).ConfigureAwait(true);

        await SendAsync(app, tenant, new ScheduleHandler.Command(new FailNoteLater(), new JobOptions(MaxAttempts: 1))).ConfigureAwait(true);
        await app.Jobs.RunDueAsync(Ct).ConfigureAwait(true);
        app.Clock.Advance(app.Services.GetRequiredService<IOptions<JobsOptions>>().Value.PollInterval);

        before.Should().Be(HealthStatus.Healthy);
        await Eventually.Async(
            async () => (await ReadinessAsync(app).ConfigureAwait(true)).Should().Be(HealthStatus.Degraded), TimeSpan.FromSeconds(30), Ct)
            .ConfigureAwait(true);
        app.SecurityEvents.Where(recorded => recorded.Type == SecurityEventTypes.JobsParked).Select(recorded => (recorded.Tenant, recorded.Resource))
            .Should().Equal(((TenantId?)tenant, "testapp.fail-note-later"));
    }

    private static async Task<App> StartAsync()
    {
        var app = new App();
        await app.InitializeAsync().ConfigureAwait(true);
        return app;
    }

    // A second host of the app on the same database, with the same clock, keys and recorded runs, and runners of its own.
    private static WebApplicationFactory<Program> OtherHostOf(App app) => app.WithWebHostBuilder(_ => { });

    private static TimeSpan ClaimDuration(App app) => app.Services.GetRequiredService<IOptions<JobsOptions>>().Value.ClaimDuration;

    // Sends the command as a user of the tenant; also returns the correlation id it was sent under.
    private static async Task<(Result Result, CorrelationId Request)> SendAsync(App app, TenantId tenant, ScheduleHandler.Command command)
    {
        (Result, CorrelationId) sent = default;
        await app.SeedAsync(tenant, Principal.User(UserId.New()), async services => sent = (
            await services.GetRequiredService<IDispatcher>().SendAsync(command, Ct).ConfigureAwait(true),
            services.GetRequiredService<IExecutionContextAccessor>().Current.CorrelationId)).ConfigureAwait(true);
        return sent;
    }

    private static async Task<List<Guid>> NotesAsync(App app, TenantId tenant)
    {
        List<Guid> notes = [];
        await app.SeedAsync(tenant, Principal.User(UserId.New()), async services =>
            notes = await services.GetRequiredService<TestAppContext>().Set<NoteData>().Select(note => note.Id).ToListAsync(Ct).ConfigureAwait(true))
            .ConfigureAwait(true);
        return notes;
    }

    private static async Task<HealthStatus> ReadinessAsync(App app) =>
        (await app.Services.GetRequiredService<HealthCheckService>().CheckHealthAsync(check => check.Tags.Contains(YafHealthTags.Ready), Ct)
            .ConfigureAwait(true)).Status;

    // The test app with the command and the job of this file; their handlers come with the others of this assembly, as in
    // FactoryJobsTests. OtherHostOf applies the same configuration, so both hosts record into one JobRuns.
    private sealed class App() : YafWebApplicationFactory<Program, TestAppContext>("app")
    {
        public JobRuns Runs { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services => services
                .AddSingleton(new TestAppInputGuard.TextStore())
                .AddYafApplication(app => app.AddHandlersFrom<JobsAcceptanceTests>())
                .AddSingleton(Runs)
                .AddSingleton(JobHandlerRegistration.Create<RecordRunLaterHandler.RecordRunLater, RecordRunLaterHandler>())
                .AddSingleton(_ => new DatabaseConnection())
                .ConfigureDbContext<TestAppContext>((provider, options) =>
                    options.AddInterceptors(provider.GetRequiredService<DatabaseConnection>())));
        }
    }

    // One host's way to the database. Once lost, the host begins no transaction, so it neither extends, settles nor releases a claim.
    private sealed class DatabaseConnection : DbTransactionInterceptor
    {
        private volatile bool _lost;

        public void Lose() => _lost = true;

        public override ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(
            DbConnection connection, TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result,
            CancellationToken cancellationToken = default) =>
            _lost ? throw new InvalidOperationException("The host has lost its database.") : ValueTask.FromResult(result);
    }

    // Schedules a job and, when asked to, fails afterwards.
    internal sealed class ScheduleHandler(IJobScheduler jobs) : IRequestHandler<ScheduleHandler.Command, Result>
    {
        public ValueTask<Result> HandleAsync(Command request, CancellationToken ct)
        {
            jobs.Schedule(request.Job, request.Options);
            return ValueTask.FromResult(request.Fails ? NoteErrors.NotFound.ToError() : Result.Success());
        }

        [UserScoped]
        internal sealed record Command(IJob Job, JobOptions? Options = null, bool Fails = false) : ICommand<Result>;
    }

    internal sealed record Run(int Attempt, TenantId? Tenant, CorrelationId Request);

    // The runs of RecordRunLater on every host of a test, recorded as they start.
    internal sealed class JobRuns
    {
        private readonly ConcurrentQueue<Run> _all = new();
        private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public IReadOnlyList<Run> All => [.. _all];

        public Task Started => _started.Task;

        public Task Released => _released.Task;

        public void Release() => _released.TrySetResult();

        // True for the first run of the test.
        public bool Add(Run run)
        {
            _all.Enqueue(run);
            return _started.TrySetResult();
        }
    }

    // Records its run; the first one of a held job then runs until the test releases it or its host stops. Every factory that adds the handlers
    // of this assembly registers this one and validates its constructor, and only the one above has JobRuns, so the run asks for it. Only the
    // generated handler registry creates it, which CA1812 does not see; creating its nested job shows the analyzer that it is used.
    internal sealed class RecordRunLaterHandler(IServiceProvider services, IExecutionContextAccessor accessor) : IJobHandler<RecordRunLaterHandler.RecordRunLater>
    {
        public async ValueTask<Result> HandleAsync(RecordRunLater job, JobContext context, CancellationToken ct)
        {
            var runs = services.GetRequiredService<JobRuns>();
            if (runs.Add(new Run(context.Attempt, accessor.Current.TenantId, accessor.Current.CorrelationId)) && job.Held)
            {
                await runs.Released.WaitAsync(ct).ConfigureAwait(false);
            }

            return Result.Success();
        }

        [Job("tests.record-run-later")]
        internal sealed record RecordRunLater(bool Held) : IJob;
    }
}

// The serializer metadata of the job of this file, which the scheduler and the runner read from the job type's assembly.
[JsonSerializable(typeof(JobsAcceptanceTests.RecordRunLaterHandler.RecordRunLater))]
internal sealed partial class JobsAcceptanceJsonContext : JsonSerializerContext;
