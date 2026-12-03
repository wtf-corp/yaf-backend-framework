using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Domain.Mementos;
using YAF.Persistence.EfCore;
using YAF.Testing;

namespace Persistence.EfCore.Tests.Tenancy;

// Npgsql over a connection string that is never opened: ToQueryString translates the query and lists its parameters, and no command reaches
// a database. The elevation case is tested in T27, with the real elevation.
public sealed class TenantFilterTests
{
    private const string UnusedConnection = "Host=localhost;Database=unused";

    [Fact]
    public void Query_FiltersByTheContextsTenant()
    {
        var tenant = TenantId.New();
        using var provider = Build(FakeExecutionContext.ForUser(UserId.New(), tenant), withApplication: true);
        using var scope = provider.CreateScope();
        using var context = Context(scope);

        var sql = context.Set<NoteData>().ToQueryString();

        sql.Should().MatchRegex($@"@ef_filter__CurrentTenantId\w*='{tenant.Value}'")
            .And.MatchRegex(@"@ef_filter__IsCrossTenant\w*='False'")
            .And.MatchRegex(@"WHERE .*n\.""TenantId"" = @ef_filter__CurrentTenantId");
    }

    [Fact]
    public void Query_WithoutAddYafApplication_FiltersByTheAccessorsTenant()
    {
        var tenant = TenantId.New();
        using var provider = Build(FakeExecutionContext.ForUser(UserId.New(), tenant), withApplication: false);
        using var scope = provider.CreateScope();
        using var context = Context(scope);

        var sql = context.Set<NoteData>().ToQueryString();

        sql.Should().MatchRegex($@"@ef_filter__CurrentTenantId\w*='{tenant.Value}'")
            .And.MatchRegex(@"WHERE .*n\.""TenantId"" = @ef_filter__CurrentTenantId");
    }

    [Fact]
    public void Query_NoTenant_MatchesNothing()
    {
        var other = TenantId.New();
        using var provider = Build(FakeExecutionContext.ForUser(UserId.New(), other).WithoutTenant(), withApplication: true);
        using var scope = provider.CreateScope();
        using var context = Context(scope);
        var tenantScope = scope.ServiceProvider.GetRequiredService<IYafDbContextServices>().TenantScope;

        var sql = context.Set<NoteData>().ToQueryString();

        tenantScope.TenantId.Should().BeNull();
        tenantScope.AdditionalTenants.Should().BeEmpty();
        tenantScope.IsCrossTenant.Should().BeFalse();
        sql.Should().MatchRegex(@"@ef_filter__IsCrossTenant\w*='False'")
            .And.MatchRegex(@"@ef_filter__AdditionalTenantIds\w*=\{\s*\}")
            .And.MatchRegex(@"WHERE .*n\.""TenantId"" = ANY")
            .And.NotContain("CurrentTenantId")
            .And.NotContain(other.Value.ToString());
    }

    [Fact]
    public void Query_AdditionalTenants_AreIncluded()
    {
        var tenant = TenantId.New();
        var additional = TenantId.New();
        using var provider = Build(
            FakeExecutionContext.ForUser(UserId.New(), tenant).WithAdditionalTenants(additional),
            withApplication: true);
        using var scope = provider.CreateScope();
        using var context = Context(scope);

        var sql = context.Set<NoteData>().ToQueryString();

        sql.Should().MatchRegex($@"@ef_filter__CurrentTenantId\w*='{tenant.Value}'")
            .And.MatchRegex($@"@ef_filter__AdditionalTenantIds\w*=.*{additional.Value}")
            .And.MatchRegex(@"WHERE .*n\.""TenantId"" = ANY \(@ef_filter__AdditionalTenantIds");
    }

    [Fact]
    public void SoftDeletable_IsFilteredByDeletedAt()
    {
        using var provider = Build(FakeExecutionContext.ForUser(UserId.New(), TenantId.New()), withApplication: true);
        using var scope = provider.CreateScope();
        using var context = Context(scope);

        var sql = context.Set<NoteData>().ToQueryString();
        var plain = context.Set<TagData>().ToQueryString();

        sql.Should().Contain("\"DeletedAt\" IS NULL");
        plain.Should().NotContain("DeletedAt");
    }

    [Fact]
    public void Filters_AreNamedTenantAndSoftDelete()
    {
        using var provider = Build(FakeExecutionContext.ForUser(UserId.New(), TenantId.New()), withApplication: true);
        using var scope = provider.CreateScope();
        using var context = Context(scope);

        var note = context.Entry(new NoteData()).Metadata.GetDeclaredQueryFilters().Select(filter => filter.Key);
        var tag = context.Entry(new TagData()).Metadata.GetDeclaredQueryFilters().Select(filter => filter.Key);

        note.Should().BeEquivalentTo("tenant", "softDelete");
        tag.Should().BeEquivalentTo("tenant");
    }

    private static NoteContext Context(IServiceScope scope) => new(
        scope.ServiceProvider.GetRequiredService<DbContextOptions<NoteContext>>(),
        scope.ServiceProvider.GetRequiredService<IYafDbContextServices>());

    private static ServiceProvider Build(IExecutionContextAccessor accessor, bool withApplication)
    {
        var services = new ServiceCollection();
        services.AddSingleton(accessor);
        services.AddSingleton(new TestClock().TimeProvider);
        if (withApplication)
        {
            services.AddYafApplication(_ => { });
        }

        services.AddYafDbContext<NoteContext>(options => options.UseNpgsql(UnusedConnection));
        return services.BuildServiceProvider();
    }

    private sealed class NoteData : AggregateData, ISoftDeletableMemento
    {
        public string Body { get; set; } = string.Empty;

        public DateTimeOffset? DeletedAt { get; set; }

        public Guid? DeletedBy { get; set; }
    }

    private sealed class TagData : AggregateData
    {
        public string Name { get; set; } = string.Empty;
    }

    private sealed class NoteContext(DbContextOptions<NoteContext> options, IYafDbContextServices services) : YafDbContext(options, services)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<NoteData>().Property(note => note.Body).HasMaxLength(200);
            modelBuilder.Entity<TagData>().Property(tag => tag.Name).HasMaxLength(200);
            modelBuilder.ApplyYafModel(this);
        }
    }
}
