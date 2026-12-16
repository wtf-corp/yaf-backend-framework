using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using Persistence.EfCore.PostgreSql.Tests.Jobs.Fixtures;
using Persistence.EfCore.PostgreSql.Tests.UnitOfWork;
using YAF.Application;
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

// The unit of work wakes the job runners after its own commit when the transaction wrote a row of yaf_jobs, best effort, as it wakes the
// outbox relay (07 §1.1, wake-up mirrors the outbox; plan 0032, T43). A job row is written by one statement and never tracked, so the
// scope's store counts the rows it wrote, and each attempt compares that count at its start and at its commit.
[Collection(YafCollections.Global)]
[Trait("Category", "Docker")]
public sealed class JobSignalTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = TenantId.New();
    private readonly TestClock _clock = new();
    private readonly CountingSignal _signal = new();
    private string? _database;

    [Fact]
    public async Task CommitThatScheduledAJob_SignalsOnce()
    {
        using var scope = await OpenAsync();

        var result = await RunAsync(scope, () =>
        {
            scope.Schedule();
            scope.Schedule();
        });

        result.ShouldSucceed();
        _signal.Count.Should().Be(1);
    }

    [Fact]
    public async Task RolledBackCommand_DoesNotSignal()
    {
        using var scope = await OpenAsync();

        var result = await RunAsync(scope, scope.Schedule, refuse: true);

        result.ShouldFailWith(CourseErrors.Refused);
        _signal.Count.Should().Be(0);
    }

    [Fact]
    public async Task CommitWithoutAJob_DoesNotSignal()
    {
        using var scope = await OpenAsync();

        var result = await RunAsync(scope, () => { });

        result.ShouldSucceed();
        _signal.Count.Should().Be(0);
    }

    [Fact]
    public async Task ThrowingSignal_DoesNotFailTheCommand()
    {
        _signal.Throws = true;
        using var scope = await OpenAsync();

        var result = await RunAsync(scope, scope.Schedule);

        result.ShouldSucceed();
        _signal.Count.Should().Be(1);
    }

    [Fact]
    public async Task AttemptThatScheduledAJobAndWasRetried_SignalsOnceForTheAttemptThatCommitted()
    {
        using var scope = await OpenAsync();
        var attempts = 0;

        var result = await scope.Get<IUnitOfWork>().ExecuteAsync(
            _ =>
            {
                scope.Schedule();
                return ++attempts == 1 ? throw new NpgsqlException("Transient", new TimeoutException()) : ValueTask.FromResult(Result.Success());
            },
            _ct);

        result.ShouldSucceed();
        attempts.Should().Be(2);
        _signal.Count.Should().Be(1);
    }

    [Fact]
    public async Task RetriedAttemptThatSchedulesNoJob_DoesNotSignal()
    {
        using var scope = await OpenAsync();
        var attempts = 0;

        var result = await scope.Get<IUnitOfWork>().ExecuteAsync(
            _ =>
            {
                if (++attempts == 1)
                {
                    scope.Schedule();
                    throw new NpgsqlException("Transient", new TimeoutException());
                }

                return ValueTask.FromResult(Result.Success());
            },
            _ct);

        result.ShouldSucceed();
        attempts.Should().Be(2);
        _signal.Count.Should().Be(0);
    }

    [Fact]
    public async Task ScheduleDetachedAsync_SignalsAfterItsOwnCommit()
    {
        using var scope = await OpenAsync();
        var afterDetached = -1;

        var result = await scope.Get<IUnitOfWork>().ExecuteAsync(
            async token =>
            {
                await scope.Get<IJobScheduler>().ScheduleDetachedAsync(new CourseReminder(Guid.CreateVersion7()), null, token).ConfigureAwait(true);
                afterDetached = _signal.Count;
                return Result.Failure(CourseErrors.Refused.ToError());
            },
            _ct);

        result.ShouldFailWith(CourseErrors.Refused);
        afterDetached.Should().Be(1);
        _signal.Count.Should().Be(1);
    }

    [Fact]
    public async Task SecondCommandInOneScopeThatSchedulesNothing_DoesNotSignal()
    {
        using var scope = await OpenAsync();
        (await RunAsync(scope, scope.Schedule)).ShouldSucceed();

        var result = await RunAsync(scope, () => { });

        result.ShouldSucceed();
        _signal.Count.Should().Be(1);
    }

    [Fact]
    public async Task SecondCommandInOneScopeAfterARolledBackOneThatScheduled_DoesNotSignal()
    {
        using var scope = await OpenAsync();
        (await RunAsync(scope, scope.Schedule, refuse: true)).ShouldFailWith(CourseErrors.Refused);

        var result = await RunAsync(scope, () => { });

        result.ShouldSucceed();
        _signal.Count.Should().Be(0);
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

    // A scope of a host with the course context, AddYafJobs, UseJobs and the counting signal, on the test's database.
    private async Task<Scope> OpenAsync()
    {
        _database ??= (await MigratedDatabase.CreateAsync(postgres, $"jobsignal_{Guid.CreateVersion7():N}", _ct).ConfigureAwait(true))
            .RuntimeConnectionString;
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
        builder.Configuration.AddInMemoryCollection([KeyValuePair.Create<string, string?>("ConnectionStrings:courses", _database)]);
        builder.Services.AddSingleton<IExecutionContextAccessor>(FakeExecutionContext.ForUser(UserId.New(), _tenant));
        builder.Services.AddSingleton(_clock.TimeProvider);
        builder.Services.AddYafApplication(_ => { });
        builder.Services.AddSingleton(JobHandlerRegistration.Create<CourseReminder, CourseReminderHandler>());
        TestKeys.AddTo(builder);
        builder.AddYafPostgres<CourseContext>("courses");
        builder.AddYafJobs(jobs => jobs.UseJobs<CourseContext>());
        builder.Services.AddSingleton<IJobSignal>(_signal);
        return new Scope(builder.Services.BuildServiceProvider());
    }

    // Counts the notifications; throws after counting when told to.
    private sealed class CountingSignal : IJobSignal
    {
        public int Count { get; private set; }

        public bool Throws { get; set; }

        public void Notify()
        {
            Count++;
            if (Throws)
            {
                throw new InvalidOperationException("The signal failed.");
            }
        }
    }

    private sealed class Scope(ServiceProvider services) : IDisposable
    {
        private readonly IServiceScope _scope = services.CreateScope();

        public T Get<T>()
            where T : notnull
            => _scope.ServiceProvider.GetRequiredService<T>();

        // Schedules a reminder of a new course.
        public void Schedule() => Get<IJobScheduler>().Schedule(new CourseReminder(Guid.CreateVersion7()));

        public void Dispose()
        {
            _scope.Dispose();
            services.Dispose();
        }
    }
}
