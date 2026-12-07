using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Domain.Mementos;
using YAF.Persistence.EfCore;
using YAF.Persistence.EfCore.Events;
using YAF.Testing;

namespace Persistence.EfCore.Tests.Events;

// 05 §2 and §8, 09 §8: a context that implements IBusinessEventsDbContext and ISecurityEventsDbContext gets yaf_business_events and
// yaf_security_events from ApplyYafModel; one that implements neither gets neither. Npgsql over a connection string that is never opened builds
// the models: no test reaches a database.
public sealed class EventStoreModelTests
{
    private const string UnusedConnection = "Host=localhost;Database=unused";

    private readonly TestClock _clock = new();

    private readonly FakeExecutionContext _accessor = FakeExecutionContext.ForUser(UserId.New(), TenantId.New());

    [Fact]
    public void ContextWithBothStores_MapsTheTwoTablesOf05()
    {
        using var provider = Build<WithEventStoresContext>();
        using var context = new WithEventStoresContext(Options<WithEventStoresContext>(provider), Services(provider));

        var model = context.Model.GetRelationalModel();

        var business = model.FindTable("yaf_business_events", schema: null)!;
        business.Columns.Select(column => column.Name).Should().BeEquivalentTo(
            "id", "tenant_id", "occurred_at", "code", "subject_id", "data", "actor", "initiator", "origin", "correlation_id", "trace_id");
        business.PrimaryKey!.Columns.Select(column => column.Name).Should().Equal("id", "occurred_at");
        business.FindColumn("data")!.StoreType.Should().Be("jsonb");
        context.Model.FindEntityType(typeof(BusinessEventRow))!.GetDeclaredQueryFilters().Select(filter => filter.Key).Should().Equal("tenant");
        var security = model.FindTable("yaf_security_events", schema: null)!;
        security.Columns.Select(column => column.Name).Should().BeEquivalentTo(
            "id", "occurred_at", "type", "severity", "tenant_id", "actor", "initiator", "origin", "client_address", "correlation_id",
            "trace_id", "outcome", "resource", "reason", "data");
        security.PrimaryKey!.Columns.Select(column => column.Name).Should().Equal("id", "occurred_at");
        security.FindColumn("data")!.StoreType.Should().Be("jsonb");
        security.FindColumn("tenant_id")!.IsNullable.Should().BeTrue();
        var securityType = context.Model.FindEntityType(typeof(SecurityEventRow))!;
        securityType.GetDeclaredQueryFilters().Should().BeEmpty();
        securityType.FindProperty(nameof(ITenantOwnedMemento.TenantId)).Should().BeNull();
        typeof(SecurityEventRow).GetCustomAttribute<SharedAcrossTenantsAttribute>()!.Reason.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void ContextWithoutThem_MapsNoTable()
    {
        using var provider = Build<WithoutEventStoresContext>();
        using var context = new WithoutEventStoresContext(Options<WithoutEventStoresContext>(provider), Services(provider));

        var mapped = new[] { typeof(BusinessEventRow), typeof(SecurityEventRow) }.Select(type => context.Model.FindEntityType(type));

        mapped.Should().AllSatisfy(entityType => entityType.Should().BeNull());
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

    private sealed class WithEventStoresContext(DbContextOptions<WithEventStoresContext> options, IYafDbContextServices services)
        : YafDbContext(options, services), IBusinessEventsDbContext, ISecurityEventsDbContext
    {
        public DbSet<BusinessEventRow> BusinessEvents => Set<BusinessEventRow>();

        public DbSet<SecurityEventRow> SecurityEvents => Set<SecurityEventRow>();

        protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.ApplyYafModel(this);
    }

    private sealed class WithoutEventStoresContext(DbContextOptions<WithoutEventStoresContext> options, IYafDbContextServices services)
        : YafDbContext(options, services)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.ApplyYafModel(this);
    }
}
