using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using Persistence.EfCore.PostgreSql.Tests.UnitOfWork;
using YAF.Application;
using YAF.Application.Context;
using YAF.Application.Idempotency;
using YAF.Application.UnitOfWork;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Persistence.EfCore;
using YAF.Persistence.EfCore.Idempotency;
using YAF.Persistence.EfCore.PostgreSql;
using YAF.Testing;
using YAF.Testing.Integration;

namespace Persistence.EfCore.PostgreSql.Tests.Idempotency;

// 08 §7 item 3; 04 §6: the idempotency step runs inside the unit of work, so the key's row is written in the command's transaction and a
// rollback takes it back with the change. Each test sends IdempotentCourseCommand with one key through IDispatcher and the default pipeline
// of a host with the course context and AddYafIdempotency, in a database of its own; the host's CourseChanged reaction counts the runs of the
// handler, which raises one event each.
[Trait("Category", "Docker")]
public sealed class IdempotencyRollbackTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private const string Key = "key-0001";

    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = TenantId.New();
    private readonly CourseId _id = CourseId.New();

    [Fact]
    public async Task AFailedCommand_StoresNoKey_AndARetryRunsTheHandler()
    {
        // The reaction refuses the first run after the handler succeeded and its result was stored, so the unit of work rolls back.
        var reaction = new CourseChangedHandler.Reaction((call, _, _, _) =>
            ValueTask.FromResult(call == 1 ? Result.Failure(CourseErrors.Refused.ToError()) : Result.Success()));
        using var services = await HostAsync(reaction);
        var command = new IdempotentCourseCommand(_id, "Course");

        var first = await SendAsync(services, command);
        var keyAfterFirst = await StoredKeyAsync(services);
        var retry = await SendAsync(services, command);

        first.ShouldFailWith(CourseErrors.Refused);
        keyAfterFirst.Should().BeFalse();
        retry.ShouldSucceed().Should().Be(_id);
        reaction.Calls.Should().Be(2);
        (await StoredKeyAsync(services)).Should().BeTrue();
        (await StoredTitleAsync(services)).Should().Be("Course");
    }

    [Fact]
    public async Task AConstraintViolationAfterTheHandler_StoresNoKey()
    {
        // The course is stored already, so the handler succeeds, its result is stored, and the flush of its course breaks the primary key
        // before any event is dispatched; the unit of work rolls back and the exception, which no error stands for, leaves the pipeline.
        using var services = await HostAsync(new CourseChangedHandler.Reaction(), Course.Create(_id, "Stored"));

        var send = async () => await SendAsync(services, new IdempotentCourseCommand(_id, "Course")).ConfigureAwait(true);

        (await send.Should().ThrowAsync<DbUpdateException>()).WithInnerException<PostgresException>()
            .Which.SqlState.Should().Be(PostgresErrorCodes.UniqueViolation);
        (await StoredKeyAsync(services)).Should().BeFalse();
        (await StoredTitleAsync(services)).Should().Be("Stored");
    }

    [Fact]
    public async Task ASucceededCommand_ReplaysOnTheRetry()
    {
        var reaction = new CourseChangedHandler.Reaction();
        using var services = await HostAsync(reaction);
        var command = new IdempotentCourseCommand(_id, "Course");

        var first = await SendAsync(services, command);
        var retry = await SendAsync(services, command);

        first.ShouldSucceed().Should().Be(_id);
        retry.ShouldSucceed().Should().Be(_id);
        reaction.Calls.Should().Be(1);
        (await StoredKeyAsync(services)).Should().BeTrue();
        (await StoredTitleAsync(services)).Should().Be("Course");
    }

    // Sends the command through the pipeline in a scope of its own, as an entry point does.
    private async Task<Result<CourseId>> SendAsync(ServiceProvider services, IdempotentCourseCommand command)
    {
        using var scope = services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IDispatcher>().SendAsync(command, _ct).ConfigureAwait(true);
    }

    // Whether the tenant's key has a row, read by a claim in a unit of work of its own: a claim finds no stored result only when there is
    // no row, whatever the request name and hash.
    private async Task<bool> StoredKeyAsync(ServiceProvider services)
    {
        using var scope = services.CreateScope();
        IdempotencyClaim? claim = null;
        (await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().ExecuteAsync(
            async _ =>
            {
                claim = await scope.ServiceProvider.GetRequiredService<IIdempotencyStore>()
                    .ClaimAsync(_tenant, Key, "tests.probe", new byte[] { 0 }, _ct).ConfigureAwait(true);
                return Result.Success();
            },
            _ct).ConfigureAwait(true)).ShouldSucceed();
        return claim != IdempotencyClaim.None;
    }

    // The title of the stored course; null when none is stored.
    private async Task<string?> StoredTitleAsync(ServiceProvider services)
    {
        using var scope = services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<CourseContext>().Courses.AsNoTracking()
            .Where(data => data.Id == _id.Value).Select(data => data.Title).SingleOrDefaultAsync(_ct).ConfigureAwait(true);
    }

    // The services of a host with the course context, the course repository, this assembly's handlers, the default pipeline and
    // AddYafIdempotency, for a user of the test's tenant who sends the test's key, on a database of its own that holds the course if given.
    private async Task<ServiceProvider> HostAsync(CourseChangedHandler.Reaction reaction, Course? stored = null)
    {
        var connectionString = stored is null
            ? (await MigratedDatabase.CreateAsync(postgres, $"idempotency_{Guid.CreateVersion7():N}", _ct).ConfigureAwait(true)).RuntimeConnectionString
            : await UnitOfWorkHost.SeedAsync(postgres, _tenant, stored, _ct).ConfigureAwait(true);
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
        builder.Configuration.AddInMemoryCollection([KeyValuePair.Create<string, string?>("ConnectionStrings:courses", connectionString)]);
        builder.Services.AddSingleton<IExecutionContextAccessor>(new KeyedExecutionContext(FakeExecutionContext.ForUser(UserId.New(), _tenant), Key));
        builder.Services.AddSingleton(new TestClock().TimeProvider);
        builder.Services.AddSingleton(reaction);
        builder.Services.AddScoped<ICourseRepository>(provider =>
            new CourseRepository(provider.GetRequiredService<CourseContext>(), provider.GetRequiredService<IAggregateTracker>()));

        // Created here, the handler is seen as used (CA1812); the registry of this assembly registers it again.
        builder.Services.AddScoped<IRequestHandler<IdempotentCourseCommand, Result<CourseId>>>(provider =>
            new IdempotentCourseCommand.Handler(provider.GetRequiredService<ICourseRepository>()));
        builder.Services.AddYafApplication(app => app.AddHandlersFrom<IdempotencyRollbackTests>().UsePipeline(pipeline => pipeline.UseDefaults()));
        TestKeys.AddTo(builder);
        builder.AddYafPostgres<CourseContext>("courses");
        builder.Services.AddYafIdempotency<CourseContext>();
        return builder.Services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
    }

    // The test model's repository on the repository base, as an app writes one (05 §3).
    private sealed class CourseRepository(CourseContext db, IAggregateTracker tracker)
        : AggregateRepository<Course, CourseId, CourseData, Course.IMemento>(db, tracker), ICourseRepository
    {
        protected override IQueryable<CourseData> WithChildren(IQueryable<CourseData> source) => source.Include(data => data.LessonRows);
    }
}
