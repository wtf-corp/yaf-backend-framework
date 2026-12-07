using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Persistence.EfCore;
using YAF.Persistence.EfCore.Protection;
using YAF.Testing;

namespace Persistence.EfCore.Tests.Protection;

// 05 §2 and §6: a context that implements ISubjectKeysDbContext gets the table yaf_subject_keys from ApplyYafModel; one that does not gets no
// such table. Npgsql over a connection string that is never opened builds the models: no test reaches a database.
public sealed class SubjectKeyModelTests
{
    private const string UnusedConnection = "Host=localhost;Database=unused";

    private readonly TestClock _clock = new();

    private readonly FakeExecutionContext _accessor = FakeExecutionContext.ForUser(UserId.New(), TenantId.New());

    [Fact]
    public void ContextWithSubjectKeys_MapsTheTableOf05()
    {
        using var provider = Build<WithSubjectKeysContext>();
        using var context = new WithSubjectKeysContext(Options<WithSubjectKeysContext>(provider), Services(provider));

        var table = context.Model.GetRelationalModel().FindTable("yaf_subject_keys", schema: null);

        table.Should().NotBeNull();
        table!.EntityTypeMappings.Select(mapping => mapping.TypeBase.ClrType).Should().Equal(typeof(SubjectKeyRow));
        table.Columns.Select(column => column.Name).Should().BeEquivalentTo(
            "id", "tenant_id", "subject_id", "wrapped_key", "created_at", "destroyed_at");
        table.PrimaryKey!.Columns.Select(column => column.Name).Should().Equal("id");
        var index = table.Indexes.Should().ContainSingle().Subject;
        index.IsUnique.Should().BeTrue();
        index.Columns.Select(column => column.Name).Should().Equal("tenant_id", "subject_id");
        index.Filter.Should().Be("destroyed_at IS NULL");
    }

    [Fact]
    public void ContextWithoutIt_MapsNoTable()
    {
        using var provider = Build<WithoutSubjectKeysContext>();
        using var context = new WithoutSubjectKeysContext(Options<WithoutSubjectKeysContext>(provider), Services(provider));

        var entityType = context.Model.FindEntityType(typeof(SubjectKeyRow));

        entityType.Should().BeNull();
    }

    [Fact]
    public void SubjectKeyRow_IsTenantOwned()
    {
        using var provider = Build<WithSubjectKeysContext>();
        using var context = new WithSubjectKeysContext(Options<WithSubjectKeysContext>(provider), Services(provider));

        var filters = context.Model.FindEntityType(typeof(SubjectKeyRow))!.GetDeclaredQueryFilters();

        filters.Select(filter => filter.Key).Should().Equal("tenant");
    }

    private static DbContextOptions<TContext> Options<TContext>(ServiceProvider provider)
        where TContext : DbContext
        => provider.GetRequiredService<DbContextOptions<TContext>>();

    private static IYafDbContextServices Services(ServiceProvider provider) => provider.GetRequiredService<IYafDbContextServices>();

    private ServiceProvider Build<TContext>()
        where TContext : YafDbContext
    {
        var services = new ServiceCollection();
        services.AddSingleton<IExecutionContextAccessor>(_accessor);
        services.AddSingleton(_clock.TimeProvider);
        services.AddYafDbContext<TContext>(options => options.UseNpgsql(UnusedConnection));
        return services.BuildServiceProvider();
    }

    private sealed class WithSubjectKeysContext(DbContextOptions<WithSubjectKeysContext> options, IYafDbContextServices services)
        : YafDbContext(options, services), ISubjectKeysDbContext
    {
        public DbSet<SubjectKeyRow> SubjectKeys => Set<SubjectKeyRow>();

        protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.ApplyYafModel(this);
    }

    private sealed class WithoutSubjectKeysContext(DbContextOptions<WithoutSubjectKeysContext> options, IYafDbContextServices services)
        : YafDbContext(options, services)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.ApplyYafModel(this);
    }
}
