using System.Diagnostics.Metrics;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Context;
using YAF.Core.Classification;
using YAF.Core.Ids;
using YAF.Domain.Mementos;
using YAF.Persistence.EfCore;
using YAF.Testing;

namespace Persistence.EfCore.Tests.Tenancy;

// The tenant of child rows (Q4 of plan 0018): a shadow property, never a member of the generated data class. Npgsql over a connection string
// that is never opened, and a last interceptor that suppresses the save: no command reaches a database.
public sealed class ChildTenantTests
{
    private const string UnusedConnection = "Host=localhost;Database=unused";

    [Fact]
    public void ChildTable_HasATenantColumn()
    {
        using var provider = Build(FakeExecutionContext.ForUser(UserId.New(), TenantId.New()));
        using var scope = provider.CreateScope();
        using var context = Context(scope);

        var property = context.Model.FindEntityType(typeof(CartLineData))!.FindProperty("TenantId");

        property.Should().NotBeNull();
        property!.IsShadowProperty().Should().BeTrue();
        property.ClrType.Should().Be<Guid>();
        property.IsNullable.Should().BeFalse();
    }

    [Fact]
    public async Task AddChild_GetsTheContextsTenant()
    {
        var tenant = TenantId.New();
        using var provider = Build(FakeExecutionContext.ForUser(UserId.New(), tenant));
        using var scope = provider.CreateScope();
        using var context = Context(scope);
        var line = new CartLineData { Id = Guid.NewGuid(), Label = "first" };
        var cart = new CartData { Id = Guid.NewGuid(), Name = "cart" };
        cart.LinesRows.Add(line);

        context.Add(cart);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        context.Entry(line).Property("TenantId").CurrentValue.Should().Be(tenant.Value);
    }

    [Fact]
    public void UpdateChild_ForeignTenant_Throws()
    {
        using var provider = Build(FakeExecutionContext.ForUser(UserId.New(), TenantId.New()));
        using var scope = provider.CreateScope();
        using var context = Context(scope);
        var line = new CartLineData { Id = Guid.NewGuid(), Label = "first" };
        var entry = context.Attach(line);
        entry.Property("TenantId").OriginalValue = TenantId.New().Value;
        entry.Property("TenantId").CurrentValue = TenantId.New().Value;

        line.Label = "second";
        var act = () => context.SaveChanges();

        act.Should().Throw<InvalidOperationException>().Which.Message.Should().Contain(nameof(CartLineData));
    }

    [Fact]
    public void ChildQuery_IsFilteredByTenant()
    {
        var tenant = TenantId.New();
        using var provider = Build(FakeExecutionContext.ForUser(UserId.New(), tenant));
        using var scope = provider.CreateScope();
        using var context = Context(scope);

        var sql = context.Set<CartLineData>().ToQueryString();
        var filters = context.Model.FindEntityType(typeof(CartLineData))!.GetDeclaredQueryFilters().Select(filter => filter.Key);

        filters.Should().BeEquivalentTo("tenant");
        sql.Should().MatchRegex($@"@ef_filter__CurrentTenantId\w*='{tenant.Value}'")
            .And.MatchRegex(@"WHERE .*c\.""TenantId"" = @ef_filter__CurrentTenantId");
    }

    [Fact]
    public void GeneratedDataClass_HasNoTenantMember()
    {
        var members = typeof(CartLineData).GetMember("TenantId");

        members.Should().BeEmpty();
        typeof(CartLineData).Should().BeDerivedFrom<OwnedEntityData>();
    }

    private static CartContext Context(IServiceScope scope) => new(
        scope.ServiceProvider.GetRequiredService<DbContextOptions<CartContext>>(),
        scope.ServiceProvider.GetRequiredService<IYafDbContextServices>());

    // A refusal resolves the recorder, which needs logging and metrics.
    private static ServiceProvider Build(IExecutionContextAccessor accessor)
    {
        var services = new ServiceCollection().AddLogging().AddSingleton<IMeterFactory>(_ => new MeterFactory());
        services.AddSingleton(accessor);
        services.AddSingleton(new TestClock().TimeProvider);
        services.AddYafDbContext<CartContext>(options => options.UseNpgsql(UnusedConnection).AddInterceptors(new SuppressSave()));
        return services.BuildServiceProvider();
    }

    // The project has no Microsoft.Extensions.Diagnostics, so no AddMetrics: the recorder gets its meter from this factory.
    private sealed class MeterFactory : IMeterFactory
    {
        private readonly List<Meter> _meters = [];

        public Meter Create(MeterOptions options)
        {
            var meter = new Meter(options);
            _meters.Add(meter);
            return meter;
        }

        public void Dispose() => _meters.ForEach(meter => meter.Dispose());
    }

    private sealed class SuppressSave : SaveChangesInterceptor
    {
        public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
            => InterceptionResult<int>.SuppressWithResult(0);

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
            => ValueTask.FromResult(InterceptionResult<int>.SuppressWithResult(0));
    }

    private sealed class CartContext(DbContextOptions<CartContext> options, IYafDbContextServices services) : YafDbContext(options, services)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<CartData>(cart =>
            {
                cart.Property(data => data.Name).HasMaxLength(200);
                cart.HasMany(data => data.LinesRows).WithOne().HasForeignKey("CartId").IsRequired();
            });
            modelBuilder.Entity<CartLineData>().Property(data => data.Label).HasMaxLength(200);
            modelBuilder.ApplyYafModel(this);
        }
    }
}

internal interface ICartMemento : IAggregateMemento
{
    [PublicData]
    string Name { get; set; }

    IList<ICartLineMemento> Lines { get; }
}

internal interface ICartLineMemento : IOwnedEntityMemento
{
    [PublicData]
    string Label { get; set; }
}

[MementoData]
internal sealed partial class CartData : ICartMemento;

[MementoData]
internal sealed partial class CartLineData : ICartLineMemento;
