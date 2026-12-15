using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Persistence.EfCore;
using YAF.Persistence.EfCore.Jobs;
using YAF.Persistence.EfCore.PostgreSql;
using YAF.Testing;

namespace Persistence.EfCore.PostgreSql.Tests.Jobs;

// 07 §1, plan 0032 "Schema and migration plan" (T38): with the options AddYafPostgres adds, the deduplication index of yaf_jobs treats nulls
// as equal, so an app's migration gets NULLS NOT DISTINCT; a context without the jobs tables is left alone. No test opens a connection.
public sealed class JobsProviderModelTests
{
    [Fact]
    public void DeduplicationIndex_HasNullsNotDistinctInThePostgresModel()
    {
        var (model, script) = Read<JobsContext>((options, services) => new JobsContext(options, services));

        var index = model.FindEntityType(typeof(JobRow))!.GetIndexes().Single(index => index.GetDatabaseName() == "ix_yaf_jobs_dedup");

        index.GetAreNullsDistinct().Should().BeFalse();
        script.Should().Contain("CREATE UNIQUE INDEX ix_yaf_jobs_dedup ON yaf_jobs (tenant_id, name, dedup_key) NULLS NOT DISTINCT");
    }

    [Fact]
    public void ContextWithoutJobs_IsLeftAlone()
    {
        var (model, script) = Read<PlainContext>((options, services) => new PlainContext(options, services));

        model.FindEntityType(typeof(JobRow)).Should().BeNull();
        script.Should().NotContain("NULLS NOT DISTINCT");
    }

    // The design-time model, from which a migration is generated, and the script of the tables it creates.
    private static (IModel Model, string Script) Read<TContext>(Func<DbContextOptions<TContext>, IYafDbContextServices, TContext> create)
        where TContext : YafDbContext
    {
        var services = new ServiceCollection();
        services.AddSingleton<IExecutionContextAccessor>(FakeExecutionContext.ForUser(UserId.New(), TenantId.New()));
        services.AddSingleton(new TestClock().TimeProvider);
        services.AddYafDbContext<TContext>(options => ((IDbContextOptionsBuilderInfrastructure)options.UseNpgsql("Host=localhost;Database=unused"))
            .AddOrUpdateExtension(new PostgresOptionsExtension()));
        using var provider = services.BuildServiceProvider();
        using var context = create(provider.GetRequiredService<DbContextOptions<TContext>>(), provider.GetRequiredService<IYafDbContextServices>());
        return (context.GetService<IDesignTimeModel>().Model, context.Database.GenerateCreateScript());
    }

    private sealed class JobsContext(DbContextOptions<JobsContext> options, IYafDbContextServices services)
        : YafDbContext(options, services), IJobsDbContext
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.ApplyYafModel(this);
    }

    private sealed class PlainContext(DbContextOptions<PlainContext> options, IYafDbContextServices services) : YafDbContext(options, services)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.ApplyYafModel(this);
    }
}
