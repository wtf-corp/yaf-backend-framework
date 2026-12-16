using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Domain.Mementos;
using YAF.Persistence.EfCore;
using YAF.Persistence.EfCore.Workers;
using YAF.Testing;

namespace Persistence.EfCore.Tests.Workers;

// 05 §2, 07 §4 and plan 0032 "Schema and migration plan": a context that implements ILeasesDbContext gets yaf_leases, marked shared across
// tenants; one that does not, does not. Npgsql over a connection string that is never opened builds the models: no test reaches a database.
public sealed class LeasesModelTests
{
    private readonly IModel _model = Build<LeasesContext>((options, services) => new LeasesContext(options, services));

    [Fact]
    public void ContextWithTheInterface_MapsTheTable()
    {
        var table = _model.GetRelationalModel().FindTable("yaf_leases", schema: null);

        table.Should().NotBeNull();
        table.Columns.Select(column => column.Name).Should().BeEquivalentTo("name", "holder", "expires_at", "renewed_at");
        table.Columns.Should().AllSatisfy(column => column.IsNullable.Should().BeFalse());
        table.PrimaryKey!.Columns.Select(column => column.Name).Should().Equal("name");
    }

    [Fact]
    public void ContextWithoutIt_DoesNot()
    {
        var model = Build<PlainContext>((options, services) => new PlainContext(options, services));

        model.FindEntityType(typeof(LeaseRow)).Should().BeNull();
    }

    [Fact]
    public void Row_IsMarkedSharedWithAReason()
    {
        var entityType = _model.FindEntityType(typeof(LeaseRow))!;

        typeof(LeaseRow).GetCustomAttribute<SharedAcrossTenantsAttribute>()!.Reason.Should().NotBeNullOrWhiteSpace();
        typeof(LeaseRow).Should().NotBeAssignableTo<ITenantOwnedMemento>();
        entityType.GetDeclaredQueryFilters().Should().BeEmpty();
        entityType.FindProperty(nameof(ITenantOwnedMemento.TenantId)).Should().BeNull();
    }

    [Fact]
    public void Model_PassesTheModelCheck()
    {
        var build = () => Build<LeasesContext>((options, services) => new LeasesContext(options, services));

        build.Should().NotThrow().Which.FindEntityType(typeof(LeaseRow)).Should().NotBeNull();
    }

    [Fact]
    public void EveryString_HasALength()
    {
        var lengths = _model.FindEntityType(typeof(LeaseRow))!.GetProperties()
            .Where(property => property.ClrType == typeof(string))
            .ToDictionary(property => property.Name, property => property.GetMaxLength());

        lengths.Should().BeEquivalentTo(new Dictionary<string, int?> { [nameof(LeaseRow.Name)] = 200, [nameof(LeaseRow.Holder)] = 200 });
    }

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

    private sealed class LeasesContext(DbContextOptions<LeasesContext> options, IYafDbContextServices services)
        : YafDbContext(options, services), ILeasesDbContext
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.ApplyYafModel(this);
    }

    private sealed class PlainContext(DbContextOptions<PlainContext> options, IYafDbContextServices services) : YafDbContext(options, services)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.ApplyYafModel(this);
    }
}
