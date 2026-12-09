using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using Persistence.EfCore.PostgreSql.Tests.Pipeline;
using YAF.Application;
using YAF.Application.Authorization;
using YAF.Application.Context;
using YAF.Application.UnitOfWork;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Persistence.EfCore;
using YAF.Persistence.EfCore.PostgreSql;
using YAF.Testing;
using YAF.Testing.Integration;

namespace Persistence.EfCore.PostgreSql.Tests.UnitOfWork;

// A request dispatched inside a running unit of work joins its transaction (04 §6, §11): each test runs an entry point's work in the
// unit of work of a scope, sends a command through the dispatcher of that scope from it, and reads the stored course in a new scope.
[Trait("Category", "Docker")]
public sealed class JoinedUnitOfWorkTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = TenantId.New();
    private readonly CourseId _id = CourseId.New();

    [Fact]
    public async Task CommandDispatchedInsideAUnitOfWork_CommitsWithIt()
    {
        using var host = new UnitOfWorkHost(await SeedAsync(), _tenant, new CourseChangedHandler.Reaction());
        using var scope = host.CreateScope();

        var result = await ExecuteAsync(scope, ct => UnitOfWorkHost.SendAsync(scope, Rename("Renamed"), ct));

        result.ShouldSucceed();
        (await StoredTitleAsync(host)).Should().Be("Renamed");
    }

    [Fact]
    public async Task OuterRollback_UndoesTheDispatchedCommand()
    {
        using var host = new UnitOfWorkHost(await SeedAsync(), _tenant, new CourseChangedHandler.Reaction());
        using var scope = host.CreateScope();

        var result = await ExecuteAsync(scope, async ct =>
        {
            (await UnitOfWorkHost.SendAsync(scope, Rename("Renamed"), ct).ConfigureAwait(true)).ShouldSucceed();
            return Result.Failure(CourseErrors.Refused.ToError());
        });

        result.ShouldFailWith(CourseErrors.Refused);
        (await StoredTitleAsync(host)).Should().Be("Course");
    }

    [Fact]
    public async Task DispatchedCommandThatFails_ReturnsItsFailureAndTheOuterDecides()
    {
        using var host = new UnitOfWorkHost(await SeedAsync(), _tenant, new CourseChangedHandler.Reaction());
        using var scope = host.CreateScope();
        var refusing = new ChangeCourseHandler.Command(_id, (_, _) => ValueTask.FromResult(Result.Failure(CourseErrors.Refused.ToError())));
        Result? inner = null;

        var result = await ExecuteAsync(scope, async ct =>
        {
            (await UnitOfWorkHost.SendAsync(scope, Rename("Renamed first"), ct).ConfigureAwait(true)).ShouldSucceed();
            inner = await UnitOfWorkHost.SendAsync(scope, refusing, ct).ConfigureAwait(true);
            return Result.Success();
        });

        inner!.Value.ShouldFailWith(CourseErrors.Refused);
        result.ShouldSucceed();
        (await StoredTitleAsync(host)).Should().Be("Renamed first");
    }

    [Fact]
    public async Task DomainEventsOfTheDispatchedCommand_AreHandledBeforeItReturns()
    {
        List<string> seen = [];
        var reaction = new CourseChangedHandler.Reaction(async (_, _, context, ct) =>
        {
            seen.Add(await context.Courses.AsNoTracking().Select(data => data.Title).SingleAsync(ct).ConfigureAwait(true));
            return Result.Success();
        });
        using var host = new UnitOfWorkHost(await SeedAsync(), _tenant, reaction);
        using var scope = host.CreateScope();
        var handledOnReturn = -1;

        var result = await ExecuteAsync(scope, async ct =>
        {
            var sent = await UnitOfWorkHost.SendAsync(scope, Rename("Renamed"), ct).ConfigureAwait(true);
            handledOnReturn = reaction.Calls;
            return sent;
        });

        result.ShouldSucceed();
        handledOnReturn.Should().Be(1);
        seen.Should().Equal("Renamed");
        (await StoredTitleAsync(host)).Should().Be("Renamed");
    }

    [Fact]
    public async Task SystemOnlyRequest_FromASystemScope_Runs()
    {
        var connectionString = await SeedAsync();
        using var system = SystemHost(connectionString);
        using var scope = system.CreateScope();

        var result = await ExecuteAsync(scope, ct => UnitOfWorkHost.SendAsync(scope, new RenameAsSystemHandler.Command(_id, "Renamed"), ct));

        result.ShouldSucceed();
        using var host = new UnitOfWorkHost(connectionString, _tenant, new CourseChangedHandler.Reaction());
        (await StoredTitleAsync(host)).Should().Be("Renamed");
    }

    [Fact]
    public async Task UserScopedRequest_FromASystemScope_IsRefusedWithSystemActor()
    {
        var connectionString = await SeedAsync();
        using var system = SystemHost(connectionString);
        using var scope = system.CreateScope();

        var result = await ExecuteAsync(scope, ct => UnitOfWorkHost.SendAsync(scope, Rename("Renamed"), ct));

        result.ShouldFailWith(AuthorizationErrors.SystemActor);
        using var host = new UnitOfWorkHost(connectionString, _tenant, new CourseChangedHandler.Reaction());
        (await StoredTitleAsync(host)).Should().Be("Course");
    }

    private ChangeCourseHandler.Command Rename(string title) => ChangeCourseHandler.Command.Applying(_id, course => course.Rename(title));

    // Runs the work in the scope's unit of work, as an entry point's fixed pipeline runs a handler.
    private async Task<Result> ExecuteAsync(IServiceScope scope, Func<CancellationToken, Task<Result>> work) =>
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().ExecuteAsync(async ct => await work(ct).ConfigureAwait(true), _ct)
            .ConfigureAwait(true);

    private async Task<string> StoredTitleAsync(UnitOfWorkHost host) => (await host.StoredAsync(_id, _ct).ConfigureAwait(true))!.Title;

    private Task<string> SeedAsync() => UnitOfWorkHost.SeedAsync(postgres, _tenant, Course.Create(_id, "Course"), _ct);

    // The services of UnitOfWorkHost, in the context of the service acting by itself in the tenant, as a consumer or a job runs.
    private ServiceProvider SystemHost(string connectionString)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
        builder.Configuration.AddInMemoryCollection([KeyValuePair.Create<string, string?>("ConnectionStrings:courses", connectionString)]);
        builder.Services.AddSingleton<IExecutionContextAccessor>(FakeExecutionContext.ForSystem("test:joined-unit-of-work", _tenant));
        builder.Services.AddSingleton(new TestClock().TimeProvider);
        builder.Services.AddSingleton(new CourseChangedHandler.Reaction());
        builder.Services.AddScoped<ICourseRepository>(provider =>
            new CourseRepository(provider.GetRequiredService<CourseContext>(), provider.GetRequiredService<IAggregateTracker>()));
        builder.Services.AddYafApplication(app => app.AddHandlersFrom<UnitOfWorkHost>().UsePipeline(pipeline => pipeline.UseDefaults()));
        TestKeys.AddTo(builder);
        builder.AddYafPostgres<CourseContext>("courses");
        return builder.Services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
    }

    // Renames a stored course; only the service acting by itself may. Only the generated handler registry creates it, through dependency
    // injection, which CA1812 does not see; its command is nested in it, and creating the command shows the analyzer that it is used.
    internal sealed class RenameAsSystemHandler(ICourseRepository courses) : IRequestHandler<RenameAsSystemHandler.Command, Result>
    {
        public async ValueTask<Result> HandleAsync(Command request, CancellationToken ct)
        {
            var course = (await courses.FindAsync(request.Course, ct).ConfigureAwait(false))!;
            course.Rename(request.Title);
            await courses.UpdateAsync(course, ct).ConfigureAwait(false);
            return Result.Success();
        }

        [SystemOnly]
        internal sealed record Command(CourseId Course, string Title) : ICommand<Result>;
    }

    // The test model's repository on the repository base, as UnitOfWorkHost registers it.
    private sealed class CourseRepository(CourseContext db, IAggregateTracker tracker)
        : AggregateRepository<Course, CourseId, CourseData, Course.IMemento>(db, tracker), ICourseRepository
    {
        protected override IQueryable<CourseData> WithChildren(IQueryable<CourseData> source) => source.Include(data => data.LessonRows);
    }
}
