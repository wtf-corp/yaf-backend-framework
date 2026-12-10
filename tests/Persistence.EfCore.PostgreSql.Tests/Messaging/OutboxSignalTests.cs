using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using Persistence.EfCore.PostgreSql.Tests.Messaging.Fixtures;
using Persistence.EfCore.PostgreSql.Tests.UnitOfWork;
using YAF.Application;
using YAF.Application.Context;
using YAF.Application.UnitOfWork;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Infrastructure.Messaging;
using YAF.Infrastructure.Messaging.Outbox;
using YAF.Persistence.EfCore.Messaging;
using YAF.Persistence.EfCore.PostgreSql;
using YAF.Testing;
using YAF.Testing.Integration;

namespace Persistence.EfCore.PostgreSql.Tests.Messaging;

// The unit of work wakes the outbox relay after its own commit when the commit wrote a row of yaf_outbox, best effort (04 §6, last line of
// the listing; 06 §3.1, wake-up; plan 0027, T34).
[Trait("Category", "Docker")]
public sealed class OutboxSignalTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = TenantId.New();
    private readonly TestClock _clock = new();
    private readonly CountingSignal _signal = new();
    private string? _database;

    [Fact]
    public async Task Commit_WithAnOutboxRow_NotifiesOnce()
    {
        using var scope = await OpenAsync();

        var result = await scope.Get<IUnitOfWork>().ExecuteAsync(
            token =>
            {
                scope.Get<IOutboxStore>().Add(Message());
                scope.Get<IOutboxStore>().Add(Message());
                return ValueTask.FromResult(Result.Success());
            },
            _ct);

        result.ShouldSucceed();
        _signal.Count.Should().Be(1);
    }

    [Fact]
    public async Task Commit_WithoutOne_DoesNotNotify()
    {
        using var scope = await OpenAsync();

        var result = await scope.Get<IUnitOfWork>().ExecuteAsync(
            token =>
            {
                AddCourse(scope.Context);
                return ValueTask.FromResult(Result.Success());
            },
            _ct);

        result.ShouldSucceed();
        _signal.Count.Should().Be(0);
    }

    [Fact]
    public async Task Rollback_DoesNotNotify()
    {
        using var scope = await OpenAsync();

        var result = await scope.Get<IUnitOfWork>().ExecuteAsync(
            async token =>
            {
                scope.Get<IOutboxStore>().Add(Message());
                await scope.Context.SaveChangesAsync(token).ConfigureAwait(true);
                return Result.Failure(CourseErrors.Refused.ToError());
            },
            _ct);

        result.ShouldFailWith(CourseErrors.Refused);
        _signal.Count.Should().Be(0);
    }

    [Fact]
    public async Task HostWithoutMessaging_CommitsAsBefore()
    {
        using var scope = await OpenAsync(messaging: false);
        var course = CourseId.New();

        var result = await scope.Get<IUnitOfWork>().ExecuteAsync(
            token =>
            {
                AddCourse(scope.Context, course);
                return ValueTask.FromResult(Result.Success());
            },
            _ct);

        result.ShouldSucceed();
        scope.Services.GetService<IOutboxSignal>().Should().BeNull();
        using var reader = await OpenAsync(messaging: false);
        (await reader.Context.Courses.AsNoTracking().AnyAsync(data => data.Id == course.Value, _ct)).Should().BeTrue();
    }

    [Fact]
    public async Task SignalThatThrows_DoesNotFailTheCommand()
    {
        _signal.Throws = true;
        using var scope = await OpenAsync();

        var result = await scope.Get<IUnitOfWork>().ExecuteAsync(
            token =>
            {
                scope.Get<IOutboxStore>().Add(Message());
                return ValueTask.FromResult(Result.Success());
            },
            _ct);

        result.ShouldSucceed();
        _signal.Count.Should().Be(1);
        using var reader = await OpenAsync();
        (await reader.Context.Outbox.AsNoTracking().CountAsync(_ct)).Should().Be(1);
    }

    [Fact]
    public async Task JoinedRun_LeavesTheNotifyToTheOuterCommit()
    {
        using var scope = await OpenAsync();
        var unitOfWork = scope.Get<IUnitOfWork>();
        var afterInner = -1;

        var result = await unitOfWork.ExecuteAsync(
            async token =>
            {
                var inner = await unitOfWork.ExecuteAsync(
                    _ =>
                    {
                        scope.Get<IOutboxStore>().Add(Message());
                        return ValueTask.FromResult(Result.Success());
                    },
                    token).ConfigureAwait(true);
                inner.ShouldSucceed();
                afterInner = _signal.Count;
                return Result.Success();
            },
            _ct);

        result.ShouldSucceed();
        afterInner.Should().Be(0);
        _signal.Count.Should().Be(1);
    }

    private static void AddCourse(CourseContext context, CourseId? id = null)
    {
        var course = new CourseData();
        Course.Create(id ?? CourseId.New(), "Domain modelling").Snapshot(course);
        context.Courses.Add(course);
    }

    private OutboxMessage Message() => new(MessageId.From(Guid.CreateVersion7()), _tenant, "tests.course-opened.v1", "{}", _clock.Now);

    // A scope of a host with the course context, and with UseOutbox and the counting signal unless messaging is false.
    private async Task<Scope> OpenAsync(bool messaging = true)
    {
        _database ??= (await MigratedDatabase.CreateAsync(postgres, $"signal_{Guid.CreateVersion7():N}", _ct).ConfigureAwait(true))
            .RuntimeConnectionString;
        return new Scope(_database, FakeExecutionContext.ForUser(UserId.New(), _tenant), _clock, messaging ? _signal : null);
    }

    // Counts the notifications; throws after counting when told to.
    private sealed class CountingSignal : IOutboxSignal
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

    private sealed class Scope : IDisposable
    {
        private readonly ServiceProvider _services;
        private readonly IServiceScope _scope;

        public Scope(string connectionString, FakeExecutionContext context, TestClock clock, IOutboxSignal? signal)
        {
            var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
            builder.Configuration.AddInMemoryCollection([
                KeyValuePair.Create<string, string?>("ConnectionStrings:courses", connectionString),
                KeyValuePair.Create<string, string?>("Messaging:App", "tests"),
                KeyValuePair.Create<string, string?>("Messaging:Service", "courses"),
                KeyValuePair.Create<string, string?>("Messaging:Transport", "InMemory"),
            ]);
            builder.Services.AddSingleton<IExecutionContextAccessor>(context);
            builder.Services.AddSingleton(clock.TimeProvider);
            builder.Services.AddYafApplication(_ => { });
            TestKeys.AddTo(builder);
            builder.AddYafPostgres<CourseContext>("courses");
            if (signal is not null)
            {
                builder.Services.AddScoped<IOutboxClaims>(provider =>
                    new FakeOutboxClaims(provider.GetRequiredService<CourseContext>(), clock.TimeProvider));
                builder.AddYafMessaging(messaging => messaging.UseOutbox<CourseContext>().PublishEventsFrom(typeof(CourseOpenedV1).Assembly));
                builder.Services.AddSingleton(signal);
            }

            _services = builder.Services.BuildServiceProvider();
            _scope = _services.CreateScope();
            Context = Get<CourseContext>();
        }

        public CourseContext Context { get; }

        public IServiceProvider Services => _scope.ServiceProvider;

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
