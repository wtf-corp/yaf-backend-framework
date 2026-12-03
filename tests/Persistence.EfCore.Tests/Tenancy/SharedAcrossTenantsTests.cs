using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Persistence.EfCore;
using YAF.Testing;

namespace Persistence.EfCore.Tests.Tenancy;

// 05 §4: a table without a tenant is marked [SharedAcrossTenants("reason")], or the model fails to build. Npgsql over a connection string
// that is never opened builds the models: no test reaches a database.
public sealed class SharedAcrossTenantsTests
{
    private const string UnusedConnection = "Host=localhost;Database=unused";

    private readonly FakeExecutionContext _accessor = FakeExecutionContext.ForUser(UserId.New(), TenantId.New());

    [Fact]
    public void TableWithoutTenantOrReason_FailsTheModelCheck()
    {
        using var provider = Build<UnmarkedContext>();
        using var context = new UnmarkedContext(Options<UnmarkedContext>(provider), Services(provider));

        var act = () => context.Entry(new RateData());

        act.Should().Throw<InvalidOperationException>().WithMessage($"*{nameof(RateData)}*{nameof(SharedAcrossTenantsAttribute)}*");
    }

    [Fact]
    public void MarkedTable_Passes()
    {
        using var provider = Build<MarkedContext>();
        using var context = new MarkedContext(Options<MarkedContext>(provider), Services(provider));

        var filters = context.Entry(new CountryData()).Metadata.GetDeclaredQueryFilters();

        filters.Should().BeEmpty();
    }

    [Fact]
    public void ChildOfASharedTable_FailsTheModelCheck()
    {
        using var provider = Build<SharedChildContext>();
        using var context = new SharedChildContext(Options<SharedChildContext>(provider), Services(provider));

        var act = () => context.Entry(new SettingData());

        act.Should().Throw<InvalidOperationException>().WithMessage($"*{nameof(SettingData)}*{nameof(SharedAcrossTenantsAttribute)}*");
    }

    [Fact]
    public void ChildOfATenantOwnedTable_Passes()
    {
        using var provider = Build<ChildContext>();
        using var context = new ChildContext(Options<ChildContext>(provider), Services(provider));

        var order = context.Entry(new OrderData { Lines = [new LineData()] });

        order.Collection(data => data.Lines).Metadata.TargetEntityType.ClrType.Should().Be<LineData>();
        order.Reference(data => data.Note).Metadata.TargetEntityType.IsOwned().Should().BeTrue();
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void EmptyReason_Throws(string reason)
    {
        var act = () => new SharedAcrossTenantsAttribute(reason);

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void MigrationHistory_IsLeftAlone()
    {
        using var provider = Build<MarkedContext>();
        using var context = new MarkedContext(Options<MarkedContext>(provider), Services(provider));

        var script = context.GetService<IHistoryRepository>().GetCreateIfNotExistsScript();

        script.Should().Contain("__EFMigrationsHistory");
        typeof(HistoryRow).IsDefined(typeof(SharedAcrossTenantsAttribute), inherit: false).Should().BeFalse();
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
        services.AddSingleton(new TestClock().TimeProvider);
        services.AddYafDbContext<TContext>(options => options.UseNpgsql(UnusedConnection));
        return services.BuildServiceProvider();
    }

    private sealed class RateData
    {
        public Guid Id { get; set; }
    }

    [SharedAcrossTenants("test fixture")]
    private sealed class CountryData
    {
        public Guid Id { get; set; }
    }

    private sealed class OrderData : AggregateData
    {
        public List<LineData> Lines { get; set; } = [];

        public NoteData Note { get; set; } = new();
    }

    private sealed class LineData
    {
        public Guid Id { get; set; }
    }

    private sealed class NoteData
    {
        public int Length { get; set; }
    }

    private sealed class UnmarkedContext(DbContextOptions<UnmarkedContext> options, IYafDbContextServices services) : YafDbContext(options, services)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<RateData>();
            modelBuilder.ApplyYafModel(this);
        }
    }

    private sealed class MarkedContext(DbContextOptions<MarkedContext> options, IYafDbContextServices services) : YafDbContext(options, services)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<CountryData>();
            modelBuilder.ApplyYafModel(this);
        }
    }

    private sealed class SettingData
    {
        public Guid Id { get; set; }

        public Guid CountryId { get; set; }
    }

    // An unmarked table whose required foreign key points at a shared one: the marker of the principal does not cover it.
    private sealed class SharedChildContext(DbContextOptions<SharedChildContext> options, IYafDbContextServices services)
        : YafDbContext(options, services)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<SettingData>().HasOne<CountryData>().WithMany().HasForeignKey(data => data.CountryId).IsRequired();
            modelBuilder.ApplyYafModel(this);
        }
    }

    // A child row by a required foreign key, and an owned type in its owner's table.
    private sealed class ChildContext(DbContextOptions<ChildContext> options, IYafDbContextServices services) : YafDbContext(options, services)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<OrderData>(order =>
            {
                order.HasMany(data => data.Lines).WithOne().HasForeignKey("OrderId").IsRequired();
                order.OwnsOne(data => data.Note);
            });
            modelBuilder.ApplyYafModel(this);
        }
    }
}
