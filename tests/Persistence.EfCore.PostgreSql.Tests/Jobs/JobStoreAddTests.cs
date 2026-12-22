using System.Diagnostics;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Npgsql;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using Persistence.EfCore.PostgreSql.Tests.Jobs.Fixtures;
using Persistence.EfCore.PostgreSql.Tests.Protection;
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
using YAF.Persistence.EfCore;
using YAF.Persistence.EfCore.Jobs;
using YAF.Persistence.EfCore.PostgreSql;
using YAF.Testing;
using YAF.Testing.Integration;

namespace Persistence.EfCore.PostgreSql.Tests.Jobs;

// The store of UseJobs on the test model, as the runtime role (07 §1, §5 item 1; plan 0032, deviation 10, "How a row is written"; T40): a
// scheduled job's row is written at once by the provider's one statement in the unit of work's transaction, without a flush, and a key held
// by a pending or running row makes a second schedule a no-op. A row is set running or succeeded by the tests' own SQL.
[Collection(YafCollections.Global)]
[Trait("Category", "Docker")]
public sealed class JobStoreAddTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = TenantId.New();
    private readonly TestClock _clock = new();
    private readonly CountingSignal _signal = new();
    private string? _database;

    [Fact]
    public async Task RolledBackCommand_LeavesNoRow()
    {
        using var scope = await OpenAsync(Tenant());

        var result = await RunAsync(scope, () => scope.Schedule(), refuse: true);

        result.ShouldFailWith(CourseErrors.Refused);
        (await RowsAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task CommittedCommand_LeavesOneRowWithTheCallersTenant()
    {
        using var scope = await OpenAsync(Tenant());

        var result = await RunAsync(scope, () => scope.Schedule());

        result.ShouldSucceed();
        (await RowsAsync()).Should().ContainSingle().Which.Should().BeEquivalentTo(new
        {
            Tenant = (Guid?)_tenant.Value, Name = "tests.course-reminder", Queue = "default", Status = "pending", Attempts = 0, ClaimNumber = 0,
            CreatedAt = _clock.Now, NotBefore = _clock.Now,
        });
    }

    [Fact]
    public async Task RetriedAttempt_WritesTheRowOnce()
    {
        using var scope = await OpenAsync(Tenant());
        var attempts = 0;

        var result = await scope.Get<IUnitOfWork>().ExecuteAsync(
            token =>
            {
                scope.Schedule();
                return ++attempts == 1 ? throw new NpgsqlException("Transient", new TimeoutException()) : ValueTask.FromResult(Result.Success());
            },
            _ct);

        result.ShouldSucceed();
        attempts.Should().Be(2);
        (await RowsAsync()).Should().ContainSingle();
    }

    [Fact]
    public async Task DuplicateKey_WhileOneIsPending_AddsNothingAndKeepsTheTransaction()
    {
        await CommitAsync(Tenant(), "course-1");
        using var scope = await OpenAsync(Tenant());
        var course = CourseId.New();

        var result = await RunAsync(scope, () =>
        {
            scope.Schedule("course-1");
            AddCourse(scope, course);
        });

        result.ShouldSucceed();
        (await RowsAsync()).Should().ContainSingle();
        (await CourseExistsAsync(course)).Should().BeTrue();
    }

    [Fact]
    public async Task DuplicateKey_WhileOneIsRunning_AddsNothing()
    {
        await CommitAsync(Tenant(), "course-1");
        await SetStatusAsync("running");

        await CommitAsync(Tenant(), "course-1");

        (await RowsAsync()).Should().ContainSingle().Which.Status.Should().Be("running");
    }

    [Fact]
    public async Task DuplicateKey_AfterTheFirstSucceeded_AddsARow()
    {
        await CommitAsync(Tenant(), "course-1");
        await SetStatusAsync("succeeded");

        await CommitAsync(Tenant(), "course-1");

        (await RowsAsync()).Select(row => row.Status).Should().BeEquivalentTo("succeeded", "pending");
    }

    [Fact]
    public async Task DuplicateKey_AppliesToJobsWithoutATenant()
    {
        var result = await ElevatedAsync(scope => RunAsync(scope, () =>
        {
            scope.Schedule("purge");
            scope.Schedule("purge");
        }));

        result.ShouldSucceed();
        (await RowsAsync()).Should().ContainSingle().Which.Tenant.Should().BeNull();
    }

    [Fact]
    public async Task TwoWritersOfOneKey_LeaveOneRow()
    {
        using var first = await OpenAsync(Tenant());
        var inserted = new TaskCompletionSource();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        // The first holds its uncommitted row until the second's insert waits for it, so the second meets the first's commit.
        var one = first.Get<IUnitOfWork>().ExecuteAsync(
            async token =>
            {
                first.Schedule("course-1");
                inserted.SetResult();
                await release.Task.WaitAsync(token).ConfigureAwait(true);
                return Result.Success();
            },
            _ct).AsTask();
        await Task.WhenAny(inserted.Task, one).WaitAsync(_ct);
        var two = Task.Run(
            async () =>
            {
                using var second = await OpenAsync(Tenant()).ConfigureAwait(true);
                return await RunAsync(second, () => second.Schedule("course-1")).ConfigureAwait(true);
            },
            _ct);
        var waited = await InsertWaitsAsync(two);
        release.SetResult();

        waited.Should().BeTrue();
        (await one.ConfigureAwait(true)).ShouldSucceed();
        (await two.ConfigureAwait(true)).ShouldSucceed();
        (await RowsAsync()).Should().ContainSingle();
    }

    [Fact]
    public async Task Schedule_StoresEveryColumnAsGiven()
    {
        var user = UserId.New();
        var context = FakeExecutionContext.ForUser(user, _tenant);
        using var scope = await OpenAsync(context);
        var course = Guid.CreateVersion7();
        var notBefore = new DateTimeOffset(2027, 3, 1, 9, 30, 15, TimeSpan.FromHours(2));
        using var activity = new Activity("tests.schedule");
        activity.SetIdFormat(ActivityIdFormat.W3C).Start();
        string? traceParent = null;

        var result = await RunAsync(scope, () =>
        {
            traceParent = Activity.Current!.Id;
            scope.Get<IJobScheduler>().Schedule(
                new CourseReminder(CourseId.From(course)), new JobOptions(notBefore, MaxAttempts: 3, Timeout: TimeSpan.FromSeconds(90)));
        });

        result.ShouldSucceed();
        traceParent.Should().NotBeNull();
        var row = (await RowsAsync()).Should().ContainSingle().Subject;
        row.Should().BeEquivalentTo(new
        {
            Initiator = $"user:{user.Value}", CorrelationId = context.CorrelationId.Value, TraceParent = traceParent,
            Timeout = (TimeSpan?)TimeSpan.FromSeconds(90), MaxAttempts = 3, NotBefore = notBefore,
        });
        using var payload = JsonDocument.Parse(row.Payload);
        payload.RootElement.GetProperty("courseId").GetGuid().Should().Be(course);
    }

    [Fact]
    public async Task ScheduleThatTheKeyTurnsIntoANoOp_DoesNotCount()
    {
        await CommitAsync(Tenant(), "course-1");
        var signalled = _signal.Count;
        using var scope = await OpenAsync(Tenant());

        var result = await RunAsync(scope, () => scope.Schedule("course-1"));

        result.ShouldSucceed();
        signalled.Should().Be(1);
        _signal.Count.Should().Be(1);
    }

    [Fact]
    public async Task JoinedRun_LeavesTheSignalToTheOuterCommit()
    {
        using var scope = await OpenAsync(Tenant());
        var afterJoined = -1;

        var result = await scope.Get<IUnitOfWork>().ExecuteAsync(
            async token =>
            {
                (await RunAsync(scope, () => scope.Schedule()).ConfigureAwait(true)).ShouldSucceed();
                afterJoined = _signal.Count;
                return Result.Success();
            },
            _ct);

        result.ShouldSucceed();
        afterJoined.Should().Be(0);
        _signal.Count.Should().Be(1);
        (await RowsAsync()).Should().ContainSingle();
    }

    [Fact]
    public async Task Schedule_DoesNotFlushTheHandlersTrackedChanges()
    {
        using var scope = await OpenAsync(Tenant());
        var course = CourseId.New();
        EntityState? state = null;

        var result = await RunAsync(scope, () =>
        {
            AddCourse(scope, course);
            scope.Schedule();
            state = scope.Context.ChangeTracker.Entries<CourseData>().Single().State;
        });

        result.ShouldSucceed();
        state.Should().Be(EntityState.Added);
        (await CourseExistsAsync(course)).Should().BeTrue();
    }

    [Fact]
    public async Task Schedule_WithAnAuditedEntityPending_Works()
    {
        using var scope = await OpenAsync(Tenant());

        var result = await scope.Get<IUnitOfWork>().ExecuteAsync(
            async token =>
            {
                await new RepositoryProtectionTests.LearnerRepository(scope.Context, scope.Get<IAggregateTracker>())
                    .AddAsync(RepositoryProtectionTests.NewLearner(1), token).ConfigureAwait(true);
                scope.Schedule();
                return Result.Success();
            },
            _ct);

        result.ShouldSucceed();
        (await RowsAsync()).Should().ContainSingle();
    }

    [Fact]
    public void UseJobs_OnAContextThatIsNotTheUnitOfWorks_Throws()
    {
        var builder = Builder("Host=localhost;Database=unused", Tenant());
        builder.AddYafPostgres<CourseContext>("courses");

        var useJobs = () => builder.AddYafJobs(jobs => jobs.UseJobs<OtherContext>());

        useJobs.Should().Throw<InvalidOperationException>().Which.Message.Should()
            .Contain(typeof(OtherContext).FullName).And.Contain(typeof(CourseContext).FullName);
    }

    [Fact]
    public async Task ScheduleDetachedAsync_CommitsThoughTheCallersUnitOfWorkRollsBack()
    {
        using var scope = await OpenAsync(Tenant());

        var result = await scope.Get<IUnitOfWork>().ExecuteAsync(
            async token =>
            {
                await scope.Get<IJobScheduler>().ScheduleDetachedAsync(new CourseReminder(CourseId.New()), null, token).ConfigureAwait(true);
                return Result.Failure(CourseErrors.Refused.ToError());
            },
            _ct);

        result.ShouldFailWith(CourseErrors.Refused);
        (await RowsAsync()).Should().ContainSingle().Which.Tenant.Should().Be(_tenant.Value);
    }

    [Fact]
    public async Task HostWithoutAProviderOfTheStatements_FailsTheStartNamingTheFix()
    {
        var builder = Builder("Host=localhost;Database=unused", Tenant());
        builder.Services.AddYafDbContext<CourseContext>(options => options.UseNpgsql("Host=localhost;Database=unused"));
        builder.AddYafJobs(jobs => jobs.UseJobs<CourseContext>());
        using var host = builder.Build();

        var start = () => host.StartAsync(_ct);

        (await start.Should().ThrowAsync<OptionsValidationException>()).Which.Message.Should()
            .Contain(nameof(IJobStatements)).And.Contain("AddYafPostgres");
    }

    private static void AddCourse(Scope scope, CourseId id)
    {
        var course = new CourseData();
        Course.Create(id, "Domain modelling").Snapshot(course);
        scope.Context.Courses.Add(course);
    }

    // Runs the work in a unit of work of the scope, which commits, or rolls back when the work is refused.
    private Task<Result> RunAsync(Scope scope, Action work, bool refuse = false)
        => scope.Get<IUnitOfWork>().ExecuteAsync(
            _ =>
            {
                work();
                return ValueTask.FromResult(refuse ? Result.Failure(CourseErrors.Refused.ToError()) : Result.Success());
            },
            _ct).AsTask();

    // Schedules one job of the context with the key in a unit of work of its own, which commits.
    private async Task CommitAsync(FakeExecutionContext context, string key)
    {
        using var scope = await OpenAsync(context).ConfigureAwait(true);
        (await RunAsync(scope, () => scope.Schedule(key)).ConfigureAwait(true)).ShouldSucceed();
    }

    // Sets every row the test's tenant sees to the state, as a runner would.
    private async Task SetStatusAsync(string status)
    {
        using var scope = await OpenAsync(Tenant()).ConfigureAwait(true);
        (await scope.Get<IUnitOfWork>().ExecuteAsync(
            async token =>
            {
                await scope.Context.Database.ExecuteSqlAsync($"UPDATE yaf_jobs SET status = {status}", token).ConfigureAwait(true);
                return Result.Success();
            },
            _ct).ConfigureAwait(true)).ShouldSucceed();
    }

    private async Task<bool> CourseExistsAsync(CourseId id)
    {
        using var scope = await OpenAsync(Tenant()).ConfigureAwait(true);
        return await scope.Context.Courses.AsNoTracking().AnyAsync(data => data.Id == id.Value, _ct).ConfigureAwait(true);
    }

    // Polls until an insert into yaf_jobs on the test's database waits for a lock; false when the writer ends first.
    private async Task<bool> InsertWaitsAsync(Task writer)
    {
        var connection = new NpgsqlConnection(_database);
        await using (connection.ConfigureAwait(true))
        {
            await connection.OpenAsync(_ct).ConfigureAwait(true);
            using var command = new NpgsqlCommand(
                "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'"
                + " AND query LIKE 'INSERT INTO%yaf_jobs%'",
                connection);
            while (!writer.IsCompleted)
            {
                if ((long)(await command.ExecuteScalarAsync(_ct).ConfigureAwait(true))! > 0)
                {
                    return true;
                }

                await Task.Delay(20, _ct).ConfigureAwait(true);
            }

            return false;
        }
    }

    // Every row of the table, of every tenant and of none, in the order of their ids.
    private Task<List<JobRow>> RowsAsync()
        => ElevatedAsync(scope => scope.Context.Set<JobRow>().AsNoTracking().OrderBy(row => row.Id).ToListAsync(_ct));

    // Runs the work in a scope of a system principal without a tenant under an elevation, as a cron job or a runner does.
    private async Task<T> ElevatedAsync<T>(Func<Scope, Task<T>> work)
    {
        using var scope = await OpenAsync(FakeExecutionContext.ForSystem("cron:tests", TenantId.New()).WithoutTenant()).ConfigureAwait(true);
        var elevation = await scope.Get<ITenantElevation>().CrossTenantAsync("job store tests", _ct).ConfigureAwait(true);
        await using (elevation.ConfigureAwait(true))
        {
            return await work(scope).ConfigureAwait(true);
        }
    }

    private FakeExecutionContext Tenant() => FakeExecutionContext.ForUser(UserId.New(), _tenant);

    private HostApplicationBuilder Builder(string connectionString, FakeExecutionContext context)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
        builder.Configuration.AddInMemoryCollection([KeyValuePair.Create<string, string?>("ConnectionStrings:courses", connectionString)]);
        builder.Services.AddSingleton<IExecutionContextAccessor>(context);
        builder.Services.AddSingleton(_clock.TimeProvider);
        builder.Services.AddYafApplication(_ => { });
        builder.Services.AddSingleton(JobHandlerRegistration.Create<CourseReminder, CourseReminderHandler>());
        TestKeys.AddTo(builder);
        return builder;
    }

    // A scope of a host with the course context, AddYafJobs and UseJobs, on the test's database, which the first call creates.
    private async Task<Scope> OpenAsync(FakeExecutionContext context)
    {
        _database ??= (await MigratedDatabase.CreateAsync(postgres, $"jobs_{Guid.CreateVersion7():N}", _ct).ConfigureAwait(true))
            .RuntimeConnectionString;
        var builder = Builder(_database, context);
        builder.AddYafPostgres<CourseContext>("courses");
        builder.AddYafJobs(jobs => jobs.UseJobs<CourseContext>());
        builder.Services.AddSingleton<IJobSignal>(_signal);
        return new Scope(builder.Services.BuildServiceProvider());
    }

    // Counts the notifications of the unit of work after a commit that wrote a job row.
    private sealed class CountingSignal : IJobSignal
    {
        public int Count { get; private set; }

        public void Notify() => Count++;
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

        // Schedules a reminder of a new course, with the deduplication key when there is one.
        public void Schedule(string? key = null)
            => Get<IJobScheduler>().Schedule(new CourseReminder(CourseId.New()), key is null ? null : new JobOptions(DeduplicationKey: key));

        public void Dispose()
        {
            _scope.Dispose();
            _services.Dispose();
        }
    }

    // A context with the jobs tables that is not the host's unit-of-work context; only its type is used.
    private abstract class OtherContext(DbContextOptions options, IYafDbContextServices services)
        : YafDbContext(options, services), IJobsDbContext;
}
