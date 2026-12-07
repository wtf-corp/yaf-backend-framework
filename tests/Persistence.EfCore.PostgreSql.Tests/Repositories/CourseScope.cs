using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using YAF.Application;
using YAF.Application.Context;
using YAF.Application.UnitOfWork;
using YAF.Core.Ids;
using YAF.Persistence.EfCore;
using YAF.Persistence.EfCore.PostgreSql;
using YAF.Testing;
using YAF.Testing.Integration;

namespace Persistence.EfCore.PostgreSql.Tests.Repositories;

// What one unit of work sees: the context registered as an app registers it, for one tenant, and the course repository. The test saves
// the context as the unit of work does; the repository never saves.
internal sealed class CourseScope : IDisposable
{
    private readonly ServiceProvider _services;
    private readonly IServiceScope _scope;

    public CourseScope(string connectionString, TenantId tenant)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
        builder.Configuration.AddInMemoryCollection([KeyValuePair.Create<string, string?>("ConnectionStrings:courses", connectionString)]);
        builder.Services.AddSingleton<IExecutionContextAccessor>(FakeExecutionContext.ForUser(UserId.New(), tenant));
        builder.Services.AddSingleton(new TestClock().TimeProvider);
        builder.Services.AddYafApplication(_ => { });
        TestKeys.AddTo(builder);
        builder.AddYafPostgres<CourseContext>("courses");
        _services = builder.Services.BuildServiceProvider();
        _scope = _services.CreateScope();
        Context = _scope.ServiceProvider.GetRequiredService<CourseContext>();
        Tracker = _scope.ServiceProvider.GetRequiredService<IAggregateTracker>();
        Repository = new CourseRepository(Context, Tracker);
    }

    public CourseContext Context { get; }

    public IAggregateTracker Tracker { get; }

    public ICourseRepository Repository { get; }

    // Creates a database, migrates it as the migrator and stores the course in it as the runtime role; returns the runtime role's connection
    // string.
    public static async Task<string> SeedAsync(YafPostgreSqlFixture postgres, TenantId tenant, Course course, CancellationToken ct)
    {
        var database = await MigratedDatabase.CreateAsync(postgres, $"repository_{Guid.CreateVersion7():N}", ct).ConfigureAwait(true);
        using var scope = new CourseScope(database.RuntimeConnectionString, tenant);
        await scope.Repository.AddAsync(course, ct).ConfigureAwait(true);
        await scope.Context.SaveChangesAsync(ct).ConfigureAwait(true);
        return database.RuntimeConnectionString;
    }

    public void Dispose()
    {
        _scope.Dispose();
        _services.Dispose();
    }

    // The test model's repository on the repository base, as an app writes one (05 §3).
    private sealed class CourseRepository(YafDbContext db, IAggregateTracker tracker)
        : AggregateRepository<Course, CourseId, CourseData, Course.IMemento>(db, tracker), ICourseRepository
    {
        protected override IQueryable<CourseData> WithChildren(IQueryable<CourseData> source) => source.Include(data => data.LessonRows);
    }
}
