using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using Persistence.EfCore.PostgreSql.Tests.Jobs.Fixtures;
using Persistence.EfCore.PostgreSql.Tests.Messaging.Fixtures;
using YAF.Application;
using YAF.Application.Context;
using YAF.Application.Jobs;
using YAF.Application.Messaging;
using YAF.Application.Registration;
using YAF.Application.UnitOfWork;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Infrastructure.Jobs;
using YAF.Infrastructure.Messaging;
using YAF.Persistence.EfCore.Jobs;
using YAF.Persistence.EfCore.Messaging;
using YAF.Persistence.EfCore.PostgreSql;
using YAF.Testing;
using YAF.Testing.Integration;

namespace Persistence.EfCore.PostgreSql.Tests.UnitOfWork;

// A row of yaf_outbox or yaf_jobs is written only in the transaction of a unit of work (06 §3; 07 §1; plan 0029, item 15; plan 0032, T44): in
// a query transaction, which saves nothing and refuses every write, publishing or scheduling throws, so that the event or job is not lost
// without an error.
[Collection(YafCollections.Global)]
[Trait("Category", "Docker")]
public sealed class WriteOutsideUnitOfWorkTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = TenantId.New();
    private readonly TestClock _clock = new();
    private string? _database;

    [Fact]
    public async Task PublishInAQueryTransaction_Throws()
    {
        using var scope = await OpenAsync();

        var query = async () => await InQueryAsync(scope, () => Publish(scope)).ConfigureAwait(true);

        await query.Should().ThrowAsync<InvalidOperationException>();
        scope.Context.ChangeTracker.Entries().Should().BeEmpty();
        (await CountAsync()).Should().Be((0, 0));
    }

    [Fact]
    public async Task ScheduleInAQueryTransaction_Throws()
    {
        using var scope = await OpenAsync();

        var query = async () => await InQueryAsync(scope, () => Schedule(scope)).ConfigureAwait(true);

        await query.Should().ThrowAsync<InvalidOperationException>();
        (await CountAsync()).Should().Be((0, 0));
    }

    [Fact]
    public async Task PublishAndScheduleInAUnitOfWork_StillWork()
    {
        using var scope = await OpenAsync();

        var result = await scope.Get<IUnitOfWork>().ExecuteAsync(
            _ =>
            {
                Publish(scope);
                Schedule(scope);
                return ValueTask.FromResult(Result.Success());
            },
            _ct);

        result.ShouldSucceed();
        (await CountAsync()).Should().Be((1, 1));
    }

    [Fact]
    public async Task Message_NamesTheContextAndTheFix()
    {
        using var scope = await OpenAsync();

        var publish = async () => await InQueryAsync(scope, () => Publish(scope)).ConfigureAwait(true);
        var schedule = async () => await InQueryAsync(scope, () => Schedule(scope)).ConfigureAwait(true);

        (await publish.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should()
            .Contain(nameof(CourseContext)).And.Contain("query").And.Contain("in the unit of work of a command");
        (await schedule.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should()
            .Contain(nameof(CourseContext)).And.Contain("query").And.Contain("in the unit of work of a command");
    }

    private static void Publish(Scope scope)
        => scope.Get<IIntegrationEventPublisher>().Publish(new CourseOpenedV1("Domain modelling"), new PublishOptions("course-1"));

    private static void Schedule(Scope scope) => scope.Get<IJobScheduler>().Schedule(new CourseReminder(Guid.CreateVersion7()));

    // Runs the write in a query transaction of the scope, as a query handler would.
    private Task<Result> InQueryAsync(Scope scope, Action write)
        => scope.Get<IQueryTransaction>().ExecuteAsync(
            _ =>
            {
                write();
                return ValueTask.FromResult(Result.Success());
            },
            _ct).AsTask();

    // The rows of yaf_outbox and of yaf_jobs the test's tenant sees.
    private async Task<(int Outbox, int Jobs)> CountAsync()
    {
        using var scope = await OpenAsync().ConfigureAwait(true);
        return (await scope.Context.Outbox.AsNoTracking().CountAsync(_ct).ConfigureAwait(true),
            await scope.Context.Set<JobRow>().AsNoTracking().CountAsync(_ct).ConfigureAwait(true));
    }

    // A scope of a host with the course context, UseOutbox and UseJobs, on the test's database, which the first call creates.
    private async Task<Scope> OpenAsync()
    {
        _database ??= (await MigratedDatabase.CreateAsync(postgres, $"uow_writes_{Guid.CreateVersion7():N}", _ct).ConfigureAwait(true))
            .RuntimeConnectionString;
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
        builder.Configuration.AddInMemoryCollection([
            KeyValuePair.Create<string, string?>("ConnectionStrings:courses", _database),
            KeyValuePair.Create<string, string?>("Messaging:App", "tests"),
            KeyValuePair.Create<string, string?>("Messaging:Service", "courses"),
            KeyValuePair.Create<string, string?>("Messaging:Transport", "InMemory"),
        ]);
        builder.Services.AddSingleton<IExecutionContextAccessor>(FakeExecutionContext.ForUser(UserId.New(), _tenant));
        builder.Services.AddSingleton(_clock.TimeProvider);
        builder.Services.AddYafApplication(_ => { });
        builder.Services.AddSingleton(JobHandlerRegistration.Create<CourseReminder, CourseReminderHandler>());
        TestKeys.AddTo(builder);
        builder.AddYafPostgres<CourseContext>("courses");
        builder.AddYafMessaging(messaging => messaging.UseOutbox<CourseContext>().PublishEventsFrom(typeof(CourseOpenedV1).Assembly));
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
