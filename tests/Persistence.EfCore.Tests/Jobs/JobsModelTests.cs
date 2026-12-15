using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Metadata.Conventions;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Domain.Mementos;
using YAF.Persistence.EfCore;
using YAF.Persistence.EfCore.Jobs;
using YAF.Testing;

namespace Persistence.EfCore.Tests.Jobs;

// 05 §2, 07 §1 and §3, plan 0032 "Schema and migration plan" and Q2: a context that implements IJobsDbContext gets yaf_jobs and
// yaf_cron_occurrences, both marked shared across tenants; one that does not gets neither. Npgsql over a connection string that is never
// opened builds the models: no test reaches a database.
public sealed class JobsModelTests
{
    private static readonly string[] s_jobColumns =
    [
        "id", "tenant_id", "name", "queue", "payload", "initiator", "correlation_id", "trace_parent", "not_before", "attempts", "max_attempts",
        "claim_no", "timeout", "claimed_by", "claimed_until", "last_error", "dedup_key", "created_at", "completed_at", "status",
    ];

    private static readonly string[] s_occurrenceColumns = ["job_name", "scheduled_for", "status", "job_id", "created_at"];

    private static readonly Type[] s_rowTypes = [typeof(JobRow), typeof(CronOccurrenceRow)];

    private readonly IModel _model = Build<JobsContext>((options, services) => new JobsContext(options, services));

    private ITable Jobs => _model.GetRelationalModel().FindTable("yaf_jobs", schema: null)!;

    [Fact]
    public void ContextWithTheInterface_MapsBothTables()
    {
        var occurrences = _model.GetRelationalModel().FindTable("yaf_cron_occurrences", schema: null)!;

        Jobs.Columns.Select(column => column.Name).Should().BeEquivalentTo(s_jobColumns);
        Jobs.PrimaryKey!.Columns.Select(column => column.Name).Should().Equal("id");
        Jobs.FindColumn("payload")!.StoreType.Should().Be("jsonb");
        Jobs.FindColumn("timeout")!.StoreType.Should().Be("interval");
        occurrences.Columns.Select(column => column.Name).Should().BeEquivalentTo(s_occurrenceColumns);
        occurrences.PrimaryKey!.Columns.Select(column => column.Name).Should().Equal("job_name", "scheduled_for");
    }

    [Fact]
    public void ContextWithoutIt_MapsNeither()
    {
        var model = Build<PlainContext>((options, services) => new PlainContext(options, services));

        s_rowTypes.Select(type => model.FindEntityType(type)).Should().AllSatisfy(entityType => entityType.Should().BeNull());
    }

    [Fact]
    public void ColumnNames_AreFixedUnderAnyNamingConvention()
    {
        var model = Build<UpperCaseContext>((options, services) => new UpperCaseContext(options, services)).GetRelationalModel();

        model.FindTable("yaf_jobs", schema: null)!.Columns.Select(column => column.Name).Should().BeEquivalentTo(s_jobColumns);
        model.FindTable("yaf_cron_occurrences", schema: null)!.Columns.Select(column => column.Name).Should().BeEquivalentTo(s_occurrenceColumns);
    }

    [Fact]
    public void TenantId_IsNullable()
    {
        var tenant = Jobs.FindColumn("tenant_id")!;

        tenant.IsNullable.Should().BeTrue();
        tenant.PropertyMappings.Single().Property.Name.Should().Be(nameof(JobRow.Tenant));
    }

    [Fact]
    public void ClaimNumber_StartsAtZero()
    {
        var claimNumber = Jobs.FindColumn("claim_no")!;

        new JobRow().ClaimNumber.Should().Be(0);
        claimNumber.StoreType.Should().Be("integer");
        claimNumber.IsNullable.Should().BeFalse();
    }

    [Fact]
    public void ClaimIndex_CoversPendingRowsOfAQueue()
        => Index("ix_yaf_jobs_claim").Should().Be(("queue,not_before,id", "status = 'pending'", false));

    [Fact]
    public void ExpiredClaimIndex_CoversRunningRowsOfAQueue()
        => Index("ix_yaf_jobs_expired_claim").Should().Be(("queue,claimed_until", "status = 'running'", false));

    [Fact]
    public void DeduplicationIndex_IsUniqueOverPendingAndRunningRows()
        => Index("ix_yaf_jobs_dedup").Should().Be(
            ("tenant_id,name,dedup_key", "status IN ('pending', 'running') AND dedup_key IS NOT NULL", true));

    [Fact]
    public void EveryString_HasALength()
    {
        var strings = s_rowTypes.SelectMany(type => _model.FindEntityType(type)!.GetProperties()).Where(property => property.ClrType == typeof(string));

        strings.Should().AllSatisfy(property => property.GetMaxLength().Should().NotBeNull());
    }

    [Fact]
    public void Model_PassesTheModelCheck()
    {
        var build = () => Build<JobsContext>((options, services) => new JobsContext(options, services));

        build.Should().NotThrow();
    }

    [Fact]
    public void BothRows_AreMarkedSharedWithAReason()
    {
        var entityTypes = s_rowTypes.Select(type => _model.FindEntityType(type)!).ToList();

        s_rowTypes.Should().AllSatisfy(type => type.GetCustomAttribute<SharedAcrossTenantsAttribute>()!.Reason.Should().NotBeNullOrWhiteSpace());
        s_rowTypes.Should().AllSatisfy(type => type.Should().NotBeAssignableTo<ITenantOwnedMemento>());
        entityTypes.Should().AllSatisfy(entityType => entityType.GetDeclaredQueryFilters().Should().BeEmpty());
        entityTypes.Should().AllSatisfy(entityType => entityType.FindProperty(nameof(ITenantOwnedMemento.TenantId)).Should().BeNull());
    }

    [Fact]
    public void Context_ShowsNoSetOfJobRows() => typeof(IJobsDbContext).GetMembers().Should().BeEmpty();

    private (string Columns, string? Filter, bool IsUnique) Index(string name)
        => Jobs.Indexes.Where(index => index.Name == name)
            .Select(index => (string.Join(",", index.Columns.Select(column => column.Name)), index.Filter, index.IsUnique)).Single();

    private static IModel Build<TContext>(Func<DbContextOptions<TContext>, IYafDbContextServices, TContext> create)
        where TContext : YafDbContext
    {
        var services = new ServiceCollection();
        services.AddSingleton<IExecutionContextAccessor>(FakeExecutionContext.ForUser(UserId.New(), TenantId.New()));
        services.AddSingleton(new TestClock().TimeProvider);
        services.AddYafDbContext<TContext>(options => options.UseNpgsql("Host=localhost;Database=unused"));
        using var provider = services.BuildServiceProvider();
        using var context = create(provider.GetRequiredService<DbContextOptions<TContext>>(), provider.GetRequiredService<IYafDbContextServices>());
        return context.Model;
    }

    private sealed class JobsContext(DbContextOptions<JobsContext> options, IYafDbContextServices services)
        : YafDbContext(options, services), IJobsDbContext
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.ApplyYafModel(this);
    }

    private sealed class UpperCaseContext(DbContextOptions<UpperCaseContext> options, IYafDbContextServices services)
        : YafDbContext(options, services), IJobsDbContext
    {
        protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
        {
            base.ConfigureConventions(configurationBuilder);
            configurationBuilder.Conventions.Add(_ => new UpperCaseColumnNames());
        }

        protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.ApplyYafModel(this);
    }

    // A naming convention of an app's own renames every column it may; an explicit name wins over it.
    private sealed class UpperCaseColumnNames : IModelFinalizingConvention
    {
        public void ProcessModelFinalizing(IConventionModelBuilder modelBuilder, IConventionContext<IConventionModelBuilder> context)
        {
            foreach (var property in modelBuilder.Metadata.GetEntityTypes().SelectMany(entityType => entityType.GetDeclaredProperties()))
            {
                property.Builder.HasColumnName(property.Name.ToUpperInvariant());
            }
        }
    }

    private sealed class PlainContext(DbContextOptions<PlainContext> options, IYafDbContextServices services) : YafDbContext(options, services)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.ApplyYafModel(this);
    }
}
