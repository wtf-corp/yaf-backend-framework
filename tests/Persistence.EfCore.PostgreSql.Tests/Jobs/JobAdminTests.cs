using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using Persistence.EfCore.PostgreSql.Tests.Jobs.Fixtures;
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

// The job admin of UseJobs, as the runtime role (07 §1.1; plan 0032, decision log, deviation 10, "What isolates yaf_jobs"; T48): it lists,
// requeues a parked job and cancels a pending or parked one, outside an elevation only for the context's tenants and never with a payload.
// Rows are written with the store and set running, succeeded or parked with the tests' own SQL.
[Collection(YafCollections.Global)]
[Trait("Category", "Docker")]
public sealed class JobAdminTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = TenantId.New();
    private readonly TestClock _clock = new();
    private YafTestDatabase? _database;

    [Fact]
    public async Task Requeue_OfAParkedJob_MakesItPendingFromAttemptZero()
    {
        var job = await AddAsync(NewJob(), "parked");
        _clock.Advance(TimeSpan.FromMinutes(5));
        using var scope = await OpenAsync(Tenant());

        var result = await scope.Get<IJobAdmin>().RequeueAsync(job.Id, _ct);

        result.ShouldSucceed();
        (await RowAsync(job)).Should().BeEquivalentTo(new
        {
            Status = "pending", Attempts = 0, NotBefore = _clock.Now, CompletedAt = (DateTimeOffset?)null, ClaimedBy = (string?)null,
        });
    }

    [Fact]
    public async Task Requeue_OfAJobThatIsNotParked_IsNotParked()
    {
        var pending = await AddAsync(NewJob(), "pending");
        var running = await AddAsync(NewJob(), "running");
        var failed = await AddAsync(NewJob(), "failed");
        using var scope = await OpenAsync(Tenant());
        var admin = scope.Get<IJobAdmin>();

        Result[] results = [await admin.RequeueAsync(pending.Id, _ct), await admin.RequeueAsync(running.Id, _ct), await admin.RequeueAsync(failed.Id, _ct)];

        results.Should().AllSatisfy(result => result.ShouldFailWith(JobErrors.NotParked));
        (await RowsAsync()).Select(row => row.Status).Should().BeEquivalentTo("pending", "running", "failed");
    }

    [Fact]
    public async Task Requeue_WhileAnOpenJobHoldsTheKey_IsDuplicateOpen()
    {
        var parked = await AddAsync(NewJob() with { DeduplicationKey = "course-1" }, "parked");
        await AddAsync(NewJob() with { DeduplicationKey = "course-1" }, "running");
        using var scope = await OpenAsync(Tenant());

        var result = await scope.Get<IJobAdmin>().RequeueAsync(parked.Id, _ct);

        result.ShouldFailWith(JobErrors.DuplicateOpen);
        (await RowAsync(parked)).Status.Should().Be("parked");
    }

    [Fact]
    public async Task ConcurrentRequeueOfOneKey_ReturnsDuplicateOpen()
    {
        var first = await AddAsync(NewJob() with { DeduplicationKey = "course-1" }, "parked");
        var second = await AddAsync(NewJob() with { DeduplicationKey = "course-1" }, "parked");
        var requeued = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var one = await OpenAsync(Tenant());
        using var two = await OpenAsync(Tenant());
        try
        {
            // The first requeue runs in a unit of work that commits only once the second requeue's session waits for it.
            var firstResult = one.Get<IUnitOfWork>().ExecuteAsync(
                async token =>
                {
                    var result = await one.Get<IJobAdmin>().RequeueAsync(first.Id, token).ConfigureAwait(true);
                    requeued.TrySetResult();
                    await release.Task.WaitAsync(token).ConfigureAwait(true);
                    return result;
                },
                _ct).AsTask();
            await (await Task.WhenAny(requeued.Task, firstResult)).ConfigureAwait(true);
            var secondResult = two.Get<IJobAdmin>().RequeueAsync(second.Id, _ct).AsTask();
            await Eventually.Async(async () => (await BlockedSessionsAsync().ConfigureAwait(true)).Should().Be(1), TimeSpan.FromSeconds(30), _ct);
            secondResult.IsCompleted.Should().BeFalse();
            release.SetResult();

            (await firstResult.ConfigureAwait(true)).ShouldSucceed();
            (await secondResult.ConfigureAwait(true)).ShouldFailWith(JobErrors.DuplicateOpen);
        }
        finally
        {
            release.TrySetResult();
        }

        (await RowAsync(first)).Status.Should().Be("pending");
        (await RowAsync(second)).Status.Should().Be("parked");
    }

    [Fact]
    public async Task Requeue_OfAKeyedJobWithoutAnOpenDuplicate_KeepsItsKey()
    {
        var parked = await AddAsync(NewJob() with { DeduplicationKey = "course-1" }, "parked");
        using var scope = await OpenAsync(Tenant());

        var result = await scope.Get<IJobAdmin>().RequeueAsync(parked.Id, _ct);
        var duplicate = await TryAddAsync(NewJob() with { DeduplicationKey = "course-1" });

        result.ShouldSucceed();
        (await RowAsync(parked)).Should().BeEquivalentTo(new { Status = "pending", DeduplicationKey = "course-1" });
        duplicate.Should().BeFalse();
    }

    [Fact]
    public async Task Cancel_OfAPendingOrParkedJob_FailsItWithTheReason()
    {
        var pending = await AddAsync(NewJob(), "pending");
        var parked = await AddAsync(NewJob(), "parked");
        _clock.Advance(TimeSpan.FromMinutes(5));
        using var scope = await OpenAsync(Tenant());
        var admin = scope.Get<IJobAdmin>();

        Result[] results = [await admin.CancelAsync(pending.Id, "course withdrawn", _ct), await admin.CancelAsync(parked.Id, "course withdrawn", _ct)];

        results.Should().OnlyContain(result => result.IsSuccess);
        (await RowsAsync()).Should().AllBeEquivalentTo(new
        {
            Status = "failed", LastError = "course withdrawn", CompletedAt = (DateTimeOffset?)_clock.Now, ClaimedBy = (string?)null,
        });
    }

    [Fact]
    public async Task CancelReason_IsCutWithoutSplittingASurrogatePair()
    {
        var cut = await AddAsync(NewJob(), "pending");
        var whole = await AddAsync(NewJob(), "pending");
        using var scope = await OpenAsync(Tenant());
        var admin = scope.Get<IJobAdmin>();

        // A pair that would straddle the limit of 1000 is dropped whole; one that ends at the limit is kept.
        Result[] results =
        [
            await admin.CancelAsync(cut.Id, new string('a', 999) + "\U0001F600" + "b", _ct),
            await admin.CancelAsync(whole.Id, new string('a', 998) + "\U0001F600" + "b", _ct),
        ];

        results.Should().OnlyContain(result => result.IsSuccess);
        (await RowAsync(cut)).LastError.Should().Be(new string('a', 999));
        (await RowAsync(whole)).LastError.Should().Be(new string('a', 998) + "\U0001F600");
    }

    [Fact]
    public async Task BlankReason_IsRefused()
    {
        var pending = await AddAsync(NewJob(), "pending");
        using var scope = await OpenAsync(Tenant());
        var admin = scope.Get<IJobAdmin>();

        await FluentActions.Awaiting(() => admin.CancelAsync(pending.Id, "", _ct).AsTask()).Should().ThrowAsync<ArgumentException>();
        await FluentActions.Awaiting(() => admin.CancelAsync(pending.Id, "   ", _ct).AsTask()).Should().ThrowAsync<ArgumentException>();
        await FluentActions.Awaiting(() => admin.CancelAsync(pending.Id, null!, _ct).AsTask()).Should().ThrowAsync<ArgumentNullException>();
        (await RowAsync(pending)).Status.Should().Be("pending");
    }

    [Fact]
    public async Task LimitBelowOne_IsRefused()
    {
        using var scope = await OpenAsync(Tenant());
        var admin = scope.Get<IJobAdmin>();

        await FluentActions.Awaiting(() => admin.ListAsync(null, 0, _ct).AsTask()).Should().ThrowAsync<ArgumentOutOfRangeException>();
        await FluentActions.Awaiting(() => admin.ListAsync(JobStatus.Parked, -1, _ct).AsTask()).Should().ThrowAsync<ArgumentOutOfRangeException>();
    }

    [Fact]
    public async Task Cancel_OfARunningOrFinishedJob_IsNotOpen()
    {
        var running = await AddAsync(NewJob(), "running");
        var succeeded = await AddAsync(NewJob(), "succeeded");
        var failed = await AddAsync(NewJob(), "failed");
        using var scope = await OpenAsync(Tenant());
        var admin = scope.Get<IJobAdmin>();

        Result[] results =
        [
            await admin.CancelAsync(running.Id, "x", _ct), await admin.CancelAsync(succeeded.Id, "x", _ct), await admin.CancelAsync(failed.Id, "x", _ct),
        ];

        results.Should().AllSatisfy(result => result.ShouldFailWith(JobErrors.NotOpen));
        (await RowsAsync()).Select(row => row.Status).Should().BeEquivalentTo("running", "succeeded", "failed");
    }

    [Fact]
    public async Task UnknownOrForeignId_IsNotFound()
    {
        var foreign = await AddAsync(NewJob(TenantId.New()), "parked");
        var withoutTenant = await AddAsync(NewJob(tenant: null), "parked");
        using var scope = await OpenAsync(Tenant());
        var admin = scope.Get<IJobAdmin>();

        Result[] results =
        [
            await admin.RequeueAsync(JobId.New(), _ct), await admin.RequeueAsync(foreign.Id, _ct), await admin.RequeueAsync(withoutTenant.Id, _ct),
            await admin.CancelAsync(JobId.New(), "x", _ct), await admin.CancelAsync(foreign.Id, "x", _ct), await admin.CancelAsync(withoutTenant.Id, "x", _ct),
        ];

        results.Should().AllSatisfy(result => result.ShouldFailWith(JobErrors.NotFound));
        (await RowsAsync()).Should().OnlyContain(row => row.Status == "parked");
    }

    [Fact]
    public async Task List_ShowsOnlyTheCallersTenant()
    {
        var (first, second) = await TenantsJobsAsync();
        using var scope = await OpenAsync(Tenant());
        var admin = scope.Get<IJobAdmin>();

        var all = await admin.ListAsync(null, 10, _ct);
        var parked = await admin.ListAsync(JobStatus.Parked, 10, _ct);
        var oldest = await admin.ListAsync(null, 1, _ct);

        all.Select(job => job.Id).Should().Equal(first.Id, second.Id);
        parked.Select(job => job.Id).Should().Equal(second.Id);
        oldest.Select(job => job.Id).Should().Equal(first.Id);
    }

    [Fact]
    public async Task List_InsideAnElevation_ShowsEveryTenant()
    {
        var (first, second) = await TenantsJobsAsync();

        var listed = await ElevatedAsync(scope => scope.Get<IJobAdmin>().ListAsync(null, 10, _ct).AsTask());

        listed.Should().HaveCount(4).And.Contain(job => job.Tenant == null).And.Contain(job => job.Tenant != null && job.Tenant != _tenant);
        listed.Select(job => job.Id).Should().StartWith([first.Id, second.Id]);
    }

    [Fact]
    public async Task List_NeverShowsAPayload()
    {
        var payload = """{"attendee":"attendee-0001@example.test"}""";
        var job = await AddAsync(new StoredJob(JobId.New(), _tenant, "tests.course-reminder", "default", payload, CorrelationId.New(), 3, _clock.Now), "parked");
        using var scope = await OpenAsync(Tenant());

        var listed = await scope.Get<IJobAdmin>().ListAsync(null, 10, _ct);

        listed.Should().ContainSingle().Which.Should().Be(new JobInfo(job.Id, _tenant, job.Name, "default", JobStatus.Parked, 3, 3, _clock.Now,
            _clock.Now, _clock.Now, "course.refused"));
        JsonSerializer.Serialize(listed).Should().NotContain("attendee-0001");
    }

    [Fact]
    public async Task WithoutThePolicy_ListStillShowsOnlyTheCallersTenant()
    {
        var (first, second) = await TenantsJobsAsync();
        await DropThePolicyAsync();
        using var scope = await OpenAsync(Tenant());

        var listed = await scope.Get<IJobAdmin>().ListAsync(null, 10, _ct);

        listed.Select(job => job.Id).Should().Equal(first.Id, second.Id);
    }

    [Fact]
    public async Task WithoutThePolicy_RequeueAndCancelDoNotReachAnotherTenantsJob()
    {
        var parked = await AddAsync(NewJob(TenantId.New()), "parked");
        var pending = await AddAsync(NewJob(TenantId.New()), "pending");
        await DropThePolicyAsync();
        using var scope = await OpenAsync(Tenant());
        var admin = scope.Get<IJobAdmin>();

        Result[] results = [await admin.RequeueAsync(parked.Id, _ct), await admin.CancelAsync(pending.Id, "x", _ct)];

        results.Should().AllSatisfy(result => result.ShouldFailWith(JobErrors.NotFound));
        (await RowsAsync()).Select(row => row.Status).Should().BeEquivalentTo("parked", "pending");
    }

    private StoredJob NewJob() => NewJob(_tenant);

    private StoredJob NewJob(TenantId? tenant) => new(JobId.New(), tenant, "tests.course-reminder", "default", "{}", CorrelationId.New(), 3, _clock.Now);

    // Two jobs of the caller's tenant, the second one minute younger and parked, and a pending one of another tenant and one without a tenant.
    private async Task<(StoredJob First, StoredJob Second)> TenantsJobsAsync()
    {
        var first = await AddAsync(NewJob(), "pending").ConfigureAwait(true);
        _clock.Advance(TimeSpan.FromMinutes(1));
        var second = await AddAsync(NewJob(), "parked").ConfigureAwait(true);
        await AddAsync(NewJob(TenantId.New()), "pending").ConfigureAwait(true);
        await AddAsync(NewJob(tenant: null), "pending").ConfigureAwait(true);
        return (first, second);
    }

    // Drops the policy and turns row-level security off on yaf_jobs in the test's own schema: the predicate of the admin is the one layer left.
    private async Task DropThePolicyAsync()
    {
        var connection = new NpgsqlConnection((await DatabaseAsync().ConfigureAwait(true)).MigratorConnectionString);
        await using (connection.ConfigureAwait(true))
        {
            await connection.OpenAsync(_ct).ConfigureAwait(true);
            var drop = new NpgsqlCommand("DROP POLICY yaf_tenant ON yaf_jobs; ALTER TABLE yaf_jobs DISABLE ROW LEVEL SECURITY", connection);
            await using (drop.ConfigureAwait(true))
            {
                await drop.ExecuteNonQueryAsync(_ct).ConfigureAwait(true);
            }
        }
    }

    // Writes the job's row with the store, then sets its status with SQL of the test's own: a running row is claimed, a parked one has its
    // attempts at the limit and its last error, and a parked or finished one its completion.
    private async Task<StoredJob> AddAsync(StoredJob job, string status)
    {
        (await TryAddAsync(job).ConfigureAwait(true)).Should().BeTrue();
        if (status == "pending")
        {
            return job;
        }

        var until = _clock.Now.AddMinutes(1);
        (await ElevatedAsync(scope => scope.Get<IUnitOfWork>().ExecuteAsync(
            async token =>
            {
                await scope.Context.Database.ExecuteSqlAsync(
                    status switch
                    {
                        "running" => $"UPDATE yaf_jobs SET status = 'running', claimed_by = 'job-runner:default:a', claim_no = 1, claimed_until = {until} WHERE id = {job.Id.Value}",
                        "parked" => $"UPDATE yaf_jobs SET status = 'parked', attempts = max_attempts, last_error = 'course.refused', completed_at = {_clock.Now} WHERE id = {job.Id.Value}",
                        _ => $"UPDATE yaf_jobs SET status = {status}, completed_at = {_clock.Now} WHERE id = {job.Id.Value}",
                    },
                    token).ConfigureAwait(true);
                return Result.Success();
            },
            _ct).AsTask()).ConfigureAwait(true)).ShouldSucceed();
        return job;
    }

    // Writes the job's row with the store, in a unit of work of its tenant, or of an elevated scope for a job without one.
    private async Task<bool> TryAddAsync(StoredJob job)
    {
        async Task<bool> Add(Scope scope)
        {
            var written = false;
            (await scope.Get<IUnitOfWork>().ExecuteAsync(
                _ =>
                {
                    written = scope.Get<IJobStore>().TryAdd(job);
                    return ValueTask.FromResult(Result.Success());
                },
                _ct).ConfigureAwait(true)).ShouldSucceed();
            return written;
        }

        if (job.Tenant is not { } tenant)
        {
            return await ElevatedAsync(Add).ConfigureAwait(true);
        }

        using var scope = await OpenAsync(FakeExecutionContext.ForUser(UserId.New(), tenant)).ConfigureAwait(true);
        return await Add(scope).ConfigureAwait(true);
    }

    // The sessions of the test's database that wait for a lock another session holds.
    private async Task<int> BlockedSessionsAsync()
    {
        using var scope = await OpenAsync(Tenant()).ConfigureAwait(true);
        return await scope.Context.Database.SqlQuery<int>(
            $"""
            SELECT count(*)::int AS "Value" FROM pg_stat_activity
            WHERE datname = current_database() AND cardinality(pg_blocking_pids(pid)) > 0
            """).SingleAsync(_ct).ConfigureAwait(true);
    }

    private async Task<JobRow> RowAsync(StoredJob job) => (await RowsAsync().ConfigureAwait(true)).Single(row => row.Id == job.Id.Value);

    // Every row of the table, of every tenant and of none.
    private Task<List<JobRow>> RowsAsync()
        => ElevatedAsync(scope => scope.Context.Set<JobRow>().AsNoTracking().OrderBy(row => row.Id).ToListAsync(_ct));

    // Runs the work in a scope of a system principal without a tenant under an elevation.
    private async Task<T> ElevatedAsync<T>(Func<Scope, Task<T>> work)
    {
        using var scope = await OpenAsync(FakeExecutionContext.ForSystem("job-admin", TenantId.New()).WithoutTenant()).ConfigureAwait(true);
        var elevation = await scope.Get<ITenantElevation>().CrossTenantAsync("job admin tests", _ct).ConfigureAwait(true);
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
