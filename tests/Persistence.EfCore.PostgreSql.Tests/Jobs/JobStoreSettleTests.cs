using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using Persistence.EfCore.PostgreSql.Tests.Jobs.Fixtures;
using Persistence.EfCore.PostgreSql.Tests.UnitOfWork;
using YAF.Application;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Application.Jobs;
using YAF.Application.Registration;
using YAF.Application.UnitOfWork;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Infrastructure.Jobs;
using YAF.Persistence.EfCore.Jobs;
using YAF.Persistence.EfCore.PostgreSql;
using YAF.Testing;
using YAF.Testing.Integration;

namespace Persistence.EfCore.PostgreSql.Tests.Jobs;

// Settling, measuring and purging of the store of UseJobs, as the runtime role (07 §1.1; plan 0032, deviation 10, "What isolates yaf_jobs";
// T41): a settling call changes a row only while it is running with the caller's holder and claim number, and outside an elevation only a
// row of the context's tenants. A row is claimed by the tests' own SQL, since the claim is T42's.
[Collection(YafCollections.Global)]
[Trait("Category", "Docker")]
public sealed class JobStoreSettleTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private const string Holder = "job-runner:default:a";
    private const string Other = "job-runner:default:b";
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = TenantId.New();
    private readonly TestClock _clock = new();
    private YafTestDatabase? _database;

    [Fact]
    public async Task Complete_CommitsWithTheHandlersChanges()
    {
        var job = await RunningAsync(NewJob());
        using var scope = await OpenAsync(Tenant());
        var course = CourseId.New();
        var completed = false;

        var result = await RunAsync(scope, () =>
        {
            scope.Context.Courses.Add(NewCourse(course));
            completed = scope.Get<IJobStore>().Complete(job);
        });

        result.ShouldSucceed();
        completed.Should().BeTrue();
        (await RowAsync(job)).Should().BeEquivalentTo(new { Status = "succeeded", CompletedAt = (DateTimeOffset?)_clock.Now, ClaimedBy = (string?)null });
        (await CourseExistsAsync(course)).Should().BeTrue();
    }

    [Fact]
    public async Task Complete_InARolledBackUnitOfWork_LeavesTheRowRunning()
    {
        var job = await RunningAsync(NewJob());
        using var scope = await OpenAsync(Tenant());

        var result = await RunAsync(scope, () => scope.Get<IJobStore>().Complete(job), refuse: true);

        result.ShouldFailWith(CourseErrors.Refused);
        (await RowAsync(job)).Status.Should().Be("running");
    }

    [Fact]
    public async Task CompleteAsync_SettlesAJobWithoutATenantInsideTheElevation()
    {
        var job = await RunningAsync(NewJob(tenant: null));
        using var tenantScope = await OpenAsync(Tenant());

        var outside = await tenantScope.Get<IJobStore>().CompleteAsync(job, _ct);
        var inside = await ElevatedAsync(scope => scope.Get<IJobStore>().CompleteAsync(job, _ct).AsTask());

        outside.Should().BeFalse();
        inside.Should().BeTrue();
        (await RowAsync(job)).Should().BeEquivalentTo(new { Status = "succeeded", CompletedAt = (DateTimeOffset?)_clock.Now });
    }

    [Fact]
    public async Task RecordFailure_CountsTheAttemptClearsTheClaimAndSetsNotBefore()
    {
        var job = await RunningAsync(NewJob());
        var notBefore = _clock.Now.AddMinutes(5);

        var recorded = await ElevatedAsync(scope => scope.Get<IJobStore>()
            .RecordFailureAsync(job, JobStatus.Pending, 1, notBefore, "System.TimeoutException", _ct).AsTask());

        recorded.Should().BeTrue();
        (await RowAsync(job)).Should().BeEquivalentTo(new
        {
            Status = "pending", Attempts = 1, NotBefore = notBefore, LastError = "System.TimeoutException", ClaimedBy = (string?)null,
            ClaimedUntil = (DateTimeOffset?)null, ClaimNumber = 1, CompletedAt = (DateTimeOffset?)null,
        });
    }

    [Fact]
    public async Task RecordFailure_AtTheLimit_Parks()
    {
        var job = await RunningAsync(NewJob());

        var recorded = await ElevatedAsync(scope => scope.Get<IJobStore>()
            .RecordFailureAsync(job, JobStatus.Parked, job.MaxAttempts, _clock.Now.AddMinutes(5), "course.refused", _ct).AsTask());

        recorded.Should().BeTrue();
        (await RowAsync(job)).Should().BeEquivalentTo(new
        {
            Status = "parked", Attempts = job.MaxAttempts, NotBefore = _clock.Now, LastError = "course.refused", ClaimedBy = (string?)null,
            CompletedAt = (DateTimeOffset?)_clock.Now,
        });
    }

    [Fact]
    public async Task FailureRetryAndRelease_OfAKeyedJob_ReturnItToPending()
    {
        var job = NewJob() with { DeduplicationKey = "course-1" };
        var statuses = new List<string>();

        var claimed = await RunningAsync(job, claimNumber: 1);
        await ElevatedAsync(scope => scope.Get<IJobStore>().RecordFailureAsync(claimed, JobStatus.Pending, 1, _clock.Now, "x", _ct).AsTask());
        statuses.Add((await RowAsync(job)).Status);
        claimed = await ClaimAsync(job, Holder, 2);
        await ElevatedAsync(scope => scope.Get<IJobStore>().RescheduleAsync(claimed, _clock.Now, _ct).AsTask());
        statuses.Add((await RowAsync(job)).Status);
        claimed = await ClaimAsync(job, Holder, 3);
        await ElevatedAsync(async scope =>
        {
            await scope.Get<IJobStore>().ReleaseClaimsAsync([claimed], _ct).ConfigureAwait(true);
            return true;
        });
        statuses.Add((await RowAsync(job)).Status);

        statuses.Should().Equal("pending", "pending", "pending");
        (await RowsAsync()).Should().ContainSingle();
    }

    [Fact]
    public async Task ExtendAndRelease_TouchOnlyTheHoldersRows()
    {
        var mine = await RunningAsync(NewJob());
        var other = await RunningAsync(NewJob(), Other);
        var claimedUntil = (await RowAsync(other)).ClaimedUntil;
        StoredJob[] jobs = [mine, other with { ClaimedBy = Holder }];

        await ElevatedAsync(async scope =>
        {
            await scope.Get<IJobStore>().ExtendClaimsAsync(jobs, TimeSpan.FromMinutes(5), _ct).ConfigureAwait(true);
            return true;
        });
        var extended = (await RowAsync(mine)).ClaimedUntil;
        await ElevatedAsync(async scope =>
        {
            await scope.Get<IJobStore>().ReleaseClaimsAsync(jobs, _ct).ConfigureAwait(true);
            return true;
        });

        extended.Should().Be(_clock.Now.AddMinutes(5));
        (await RowAsync(mine)).Should().BeEquivalentTo(new { Status = "pending", ClaimedBy = (string?)null, ClaimedUntil = (DateTimeOffset?)null });
        (await RowAsync(other)).Should().BeEquivalentTo(new { Status = "running", ClaimedBy = Other, ClaimedUntil = claimedUntil });
    }

    [Fact]
    public async Task Complete_ByAHolderThatLostTheClaim_ChangesNothingAndSaysSo()
    {
        var job = await RunningAsync(NewJob());
        await ClaimAsync(job, Other, 2);
        using var scope = await OpenAsync(Tenant());
        var completed = true;

        var result = await RunAsync(scope, () => completed = scope.Get<IJobStore>().Complete(job));

        result.ShouldSucceed();
        completed.Should().BeFalse();
        (await RowAsync(job)).Should().BeEquivalentTo(new { Status = "running", ClaimedBy = Other, ClaimNumber = 2 });
    }

    [Fact]
    public async Task RecordFailure_ByAHolderThatLostTheClaim_LeavesTheOtherRunnersRowRunning()
    {
        var job = await RunningAsync(NewJob());
        await ClaimAsync(job, Other, 2);

        var recorded = await ElevatedAsync(scope => scope.Get<IJobStore>()
            .RecordFailureAsync(job, JobStatus.Pending, 1, _clock.Now, "x", _ct).AsTask());

        recorded.Should().BeFalse();
        (await RowAsync(job)).Should().BeEquivalentTo(new { Status = "running", ClaimedBy = Other, Attempts = 0, LastError = (string?)null });
    }

    [Fact]
    public async Task SettleWithTheHolderOfTheClaimAndAnOlderClaimNumber_ChangesNothing()
    {
        var job = await RunningAsync(NewJob());
        await ClaimAsync(job, Holder, 2);

        var settled = await ElevatedAsync(async scope =>
        {
            var store = scope.Get<IJobStore>();
            return new[]
            {
                await store.CompleteAsync(job, _ct).ConfigureAwait(true),
                await store.RecordFailureAsync(job, JobStatus.Failed, 1, _clock.Now, "x", _ct).ConfigureAwait(true),
                await store.RescheduleAsync(job, _clock.Now, _ct).ConfigureAwait(true),
            };
        });

        settled.Should().Equal(false, false, false);
        (await RowAsync(job)).Should().BeEquivalentTo(new { Status = "running", ClaimedBy = Holder, ClaimNumber = 2 });
    }

    [Fact]
    public async Task Reschedule_ReturnsTheRowToPendingWithItsAttemptsUnchanged()
    {
        var job = NewJob();
        var claimed = await RunningAsync(job);
        await ElevatedAsync(scope => scope.Get<IJobStore>().RecordFailureAsync(claimed, JobStatus.Pending, 1, _clock.Now, "x", _ct).AsTask());
        claimed = await ClaimAsync(job, Holder, 2);
        var notBefore = _clock.Now.AddMinutes(10);

        var rescheduled = await ElevatedAsync(scope => scope.Get<IJobStore>().RescheduleAsync(claimed, notBefore, _ct).AsTask());

        rescheduled.Should().BeTrue();
        (await RowAsync(job)).Should().BeEquivalentTo(new
        {
            Status = "pending", Attempts = 1, LastError = "x", NotBefore = notBefore, ClaimedBy = (string?)null, ClaimedUntil = (DateTimeOffset?)null,
        });
    }

    [Fact]
    public async Task Measure_CountsPendingAndParkedPerQueue()
    {
        var due = NewJob() with { NotBefore = _clock.Now.AddMinutes(-3) };
        await AddAsync(due);
        await AddAsync(NewJob() with { NotBefore = _clock.Now.AddMinutes(-1) });
        await AddAsync(NewJob() with { NotBefore = _clock.Now.AddMinutes(1) });
        await AddAsync(NewJob(queue: "maintenance") with { NotBefore = _clock.Now.AddMinutes(-9) });
        var parked = await RunningAsync(NewJob());
        await ElevatedAsync(scope => scope.Get<IJobStore>().RecordFailureAsync(parked, JobStatus.Parked, 3, _clock.Now, "x", _ct).AsTask());
        await RunningAsync(NewJob());

        var backlog = await ElevatedAsync(scope => scope.Get<IJobStore>().MeasureAsync("default", _ct).AsTask());

        backlog.Should().Be(new JobBacklog(3, 1, due.NotBefore));
    }

    [Fact]
    public async Task Purge_RemovesSucceededAndFailedRowsBeforeTheInstant()
    {
        var succeeded = await RunningAsync(NewJob());
        var failed = await RunningAsync(NewJob());
        var parked = await RunningAsync(NewJob());
        var pending = NewJob();
        await AddAsync(pending);
        await ElevatedAsync(async scope =>
        {
            var store = scope.Get<IJobStore>();
            await store.CompleteAsync(succeeded, _ct).ConfigureAwait(true);
            await store.RecordFailureAsync(failed, JobStatus.Failed, 1, _clock.Now, "x", _ct).ConfigureAwait(true);
            return await store.RecordFailureAsync(parked, JobStatus.Parked, 3, _clock.Now, "x", _ct).ConfigureAwait(true);
        });
        _clock.Advance(TimeSpan.FromHours(1));
        var recent = await RunningAsync(NewJob());
        await ElevatedAsync(scope => scope.Get<IJobStore>().CompleteAsync(recent, _ct).AsTask());

        var purged = await ElevatedAsync(scope => scope.Get<IJobStore>().PurgeAsync(_clock.Now.AddMinutes(-30), _ct).AsTask());

        purged.Should().Be(2);
        (await RowsAsync()).Select(row => row.Id).Should().BeEquivalentTo([parked.Id.Value, pending.Id.Value, recent.Id.Value]);
    }

    [Fact]
    [Control("S4")]
    public async Task WithoutThePolicy_CompleteDoesNotReachAnotherTenantsJob()
    {
        var another = await RunningAsync(NewJob(TenantId.New()));
        var connection = new NpgsqlConnection((await DatabaseAsync()).MigratorConnectionString);
        await using (connection.ConfigureAwait(true))
        {
            await connection.OpenAsync(_ct);
            var drop = new NpgsqlCommand("DROP POLICY yaf_tenant ON yaf_jobs; ALTER TABLE yaf_jobs DISABLE ROW LEVEL SECURITY", connection);
            await using (drop.ConfigureAwait(true))
            {
                await drop.ExecuteNonQueryAsync(_ct);
            }
        }

        using var scope = await OpenAsync(Tenant());
        var completed = true;
        var result = await RunAsync(scope, () => completed = scope.Get<IJobStore>().Complete(another));
        var add = async () => await RunAsync(scope, () => scope.Get<IJobStore>().TryAdd(NewJob(TenantId.New()))).ConfigureAwait(true);

        result.ShouldSucceed();
        completed.Should().BeFalse();
        (await RowAsync(another)).Status.Should().Be("running");
        await add.Should().ThrowAsync<InvalidOperationException>();
        (await RowsAsync()).Should().ContainSingle();
    }

    private StoredJob NewJob(string queue = "default") => NewJob(_tenant, queue);

    private StoredJob NewJob(TenantId? tenant, string queue = "default")
        => new(JobId.New(), tenant, "tests.course-reminder", queue, "{}", CorrelationId.New(), 3, _clock.Now);

    private static CourseData NewCourse(CourseId id)
    {
        var course = new CourseData();
        Course.Create(id, "Domain modelling").Snapshot(course);
        return course;
    }

    // Writes the job's row with the store, in a unit of work of its tenant, or of an elevated scope for a job without one.
    private async Task AddAsync(StoredJob job)
    {
        Task<Result> Add(Scope scope) => RunAsync(scope, () => scope.Get<IJobStore>().TryAdd(job).Should().BeTrue());
        if (job.Tenant is not { } tenant)
        {
            (await ElevatedAsync(Add).ConfigureAwait(true)).ShouldSucceed();
            return;
        }

        using var scope = await OpenAsync(FakeExecutionContext.ForUser(UserId.New(), tenant)).ConfigureAwait(true);
        (await Add(scope).ConfigureAwait(true)).ShouldSucceed();
    }

    // Writes the job's row and claims it for the holder, as a runner's claim would.
    private async Task<StoredJob> RunningAsync(StoredJob job, string holder = Holder, int claimNumber = 1)
    {
        await AddAsync(job).ConfigureAwait(true);
        return await ClaimAsync(job, holder, claimNumber).ConfigureAwait(true);
    }

    // Sets the row running under the holder's claim with the claim number, held for one minute, with SQL of the test's own.
    private async Task<StoredJob> ClaimAsync(StoredJob job, string holder, int claimNumber)
    {
        var until = _clock.Now.AddMinutes(1);
        (await ElevatedAsync(scope => scope.Get<IUnitOfWork>().ExecuteAsync(
            async token =>
            {
                await scope.Context.Database.ExecuteSqlAsync(
                    $"UPDATE yaf_jobs SET status = 'running', claimed_by = {holder}, claim_no = {claimNumber}, claimed_until = {until} WHERE id = {job.Id.Value}",
                    token).ConfigureAwait(true);
                return Result.Success();
            },
            _ct).AsTask()).ConfigureAwait(true)).ShouldSucceed();
        return job with { ClaimedBy = holder, ClaimNumber = claimNumber };
    }

    private Task<Result> RunAsync(Scope scope, Action work, bool refuse = false)
        => scope.Get<IUnitOfWork>().ExecuteAsync(
            _ =>
            {
                work();
                return ValueTask.FromResult(refuse ? Result.Failure(CourseErrors.Refused.ToError()) : Result.Success());
            },
            _ct).AsTask();

    private async Task<bool> CourseExistsAsync(CourseId id)
    {
        using var scope = await OpenAsync(Tenant()).ConfigureAwait(true);
        return await scope.Context.Courses.AsNoTracking().AnyAsync(data => data.Id == id.Value, _ct).ConfigureAwait(true);
    }

    private async Task<JobRow> RowAsync(StoredJob job) => (await RowsAsync().ConfigureAwait(true)).Single(row => row.Id == job.Id.Value);

    // Every row of the table, of every tenant and of none.
    private Task<List<JobRow>> RowsAsync()
        => ElevatedAsync(scope => scope.Context.Set<JobRow>().AsNoTracking().OrderBy(row => row.Id).ToListAsync(_ct));

    // Runs the work in a scope of a system principal without a tenant under an elevation, as the runner does.
    private async Task<T> ElevatedAsync<T>(Func<Scope, Task<T>> work)
    {
        using var scope = await OpenAsync(FakeExecutionContext.ForSystem("job-runner", TenantId.New()).WithoutTenant()).ConfigureAwait(true);
        var elevation = await scope.Get<ITenantElevation>().CrossTenantAsync("job store tests", _ct).ConfigureAwait(true);
        await using (elevation.ConfigureAwait(true))
        {
            return await work(scope).ConfigureAwait(true);
        }
    }

    private FakeExecutionContext Tenant() => FakeExecutionContext.ForUser(UserId.New(), _tenant);

    private async Task<YafTestDatabase> DatabaseAsync()
        => _database ??= await MigratedDatabase.CreateAsync(postgres, $"jobs_{Guid.CreateVersion7():N}", _ct).ConfigureAwait(true);

    // A scope of a host with the course context, AddYafJobs and UseJobs, on the test's database, which the first call creates.
    private async Task<Scope> OpenAsync(FakeExecutionContext context)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
        builder.Configuration.AddInMemoryCollection(
            [KeyValuePair.Create<string, string?>("ConnectionStrings:courses", (await DatabaseAsync().ConfigureAwait(true)).RuntimeConnectionString)]);
        builder.Services.AddSingleton<IExecutionContextAccessor>(context);
        builder.Services.AddSingleton(_clock.TimeProvider);
        builder.Services.AddYafApplication(_ => { });
        builder.Services.AddSingleton(JobHandlerRegistration.Create<CourseReminder, CourseReminderHandler>());
        TestKeys.AddTo(builder);
        builder.AddYafPostgres<CourseContext>("courses");
        builder.AddYafJobs(jobs => jobs.UseJobs<CourseContext>());
        return new Scope(builder.Services.BuildServiceProvider());
    }

    private sealed class Scope : IDisposable
    {
        private readonly ServiceProvider _services;
        private readonly IServiceScope _scope;

        public Scope(ServiceProvider services)
        {
            _services = services;
            _scope = _services.CreateScope();
            Context = Get<CourseContext>();
        }

        public CourseContext Context { get; }

        public T Get<T>()
            where T : notnull
            => _scope.ServiceProvider.GetRequiredService<T>();

        public void Dispose()
        {
            _scope.Dispose();
            _services.Dispose();
        }
    }
}
