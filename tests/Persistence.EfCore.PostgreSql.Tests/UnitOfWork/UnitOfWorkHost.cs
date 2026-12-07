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

namespace Persistence.EfCore.PostgreSql.Tests.UnitOfWork;

// The services of a service with the course context, the course repository, this assembly's handlers and the default pipeline, as an
// app registers them, for one tenant. Each scope it creates is one request's.
internal sealed class UnitOfWorkHost : IDisposable
{
    private readonly ServiceProvider _services;

    public UnitOfWorkHost(string connectionString, TenantId tenant, CourseChangedHandler.Reaction reaction)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
        builder.Configuration.AddInMemoryCollection([KeyValuePair.Create<string, string?>("ConnectionStrings:courses", connectionString)]);
        builder.Services.AddSingleton<IExecutionContextAccessor>(FakeExecutionContext.ForUser(UserId.New(), tenant));
        builder.Services.AddSingleton(new TestClock().TimeProvider);
        builder.Services.AddSingleton(reaction);
        builder.Services.AddScoped<ICourseRepository>(provider =>
            new CourseRepository(provider.GetRequiredService<CourseContext>(), provider.GetRequiredService<IAggregateTracker>()));
        builder.Services.AddYafApplication(app => app.AddHandlersFrom<UnitOfWorkHost>().UsePipeline(pipeline => pipeline.UseDefaults()));
        TestKeys.AddTo(builder);
        builder.AddYafPostgres<CourseContext>("courses");
        _services = builder.Services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
    }

    public IServiceScope CreateScope() => _services.CreateScope();

    // Sends the request through the pipeline in the scope, as an entry point does.
    public static async Task<TResult> SendAsync<TResult>(IServiceScope scope, IRequest<TResult> request, CancellationToken ct) =>
        await scope.ServiceProvider.GetRequiredService<IDispatcher>().SendAsync(request, ct).ConfigureAwait(true);

    // Sends the request through the pipeline in a scope of its own.
    public async Task<TResult> SendAsync<TResult>(IRequest<TResult> request, CancellationToken ct)
    {
        using var scope = CreateScope();
        return await SendAsync(scope, request, ct).ConfigureAwait(true);
    }

    // Reads the stored course with its lessons in a scope of its own; null when none is stored.
    public async Task<CourseData?> StoredAsync(CourseId id, CancellationToken ct)
    {
        using var scope = CreateScope();
        return await scope.ServiceProvider.GetRequiredService<CourseContext>().Courses.AsNoTracking().Include(data => data.LessonRows)
            .SingleOrDefaultAsync(data => data.Id == id.Value, ct).ConfigureAwait(true);
    }

    // Creates a database, migrates it as the migrator and stores the course in it as the runtime role, saving as a plain context does;
    // returns the runtime role's connection string.
    public static async Task<string> SeedAsync(YafPostgreSqlFixture postgres, TenantId tenant, Course course, CancellationToken ct)
    {
        var database = await MigratedDatabase.CreateAsync(postgres, $"uow_{Guid.CreateVersion7():N}", ct).ConfigureAwait(true);
        using var host = new UnitOfWorkHost(database.RuntimeConnectionString, tenant, new CourseChangedHandler.Reaction());
        using var scope = host.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<CourseContext>();
        await scope.ServiceProvider.GetRequiredService<ICourseRepository>().AddAsync(course, ct).ConfigureAwait(true);
        await context.SaveChangesAsync(ct).ConfigureAwait(true);
        return database.RuntimeConnectionString;
    }

    public void Dispose() => _services.Dispose();

    // The test model's repository on the repository base, as an app writes one (05 §3).
    private sealed class CourseRepository(CourseContext db, IAggregateTracker tracker)
        : AggregateRepository<Course, CourseId, CourseData, Course.IMemento>(db, tracker), ICourseRepository
    {
        protected override IQueryable<CourseData> WithChildren(IQueryable<CourseData> source) => source.Include(data => data.LessonRows);
    }
}
