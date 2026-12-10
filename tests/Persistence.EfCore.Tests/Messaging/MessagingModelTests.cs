using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Domain.Mementos;
using YAF.Infrastructure.Messaging;
using YAF.Persistence.EfCore;
using YAF.Persistence.EfCore.Messaging;
using YAF.Testing;

namespace Persistence.EfCore.Tests.Messaging;

// 05 §2 and §4, 06 §3, §4 and §6, plan 0027 Q5 and deviation 16: a context that implements IOutboxDbContext gets yaf_outbox, one that
// implements IInboxDbContext gets yaf_inbox and yaf_inbox_dead, each tenant-owned; UseOutbox and UseInbox take only the unit-of-work context
// that implements the interface. Npgsql over a connection string that is never opened builds the models: no test reaches a database.
public sealed class MessagingModelTests
{
    private const string UnusedConnection = "Host=localhost;Database=unused";

    private static readonly Type[] s_rowTypes = [typeof(OutboxRow), typeof(InboxRow), typeof(InboxDeadRow)];

    private readonly TestClock _clock = new();

    private readonly FakeExecutionContext _accessor = FakeExecutionContext.ForUser(UserId.New(), TenantId.New());

    [Fact]
    public void OutboxContext_MapsYafOutboxWithTheColumnsOf06AndDiscardedAt()
    {
        using var provider = Build<MessagingContext>();
        using var context = new MessagingContext(Options<MessagingContext>(provider), Services(provider));

        var outbox = context.Model.GetRelationalModel().FindTable("yaf_outbox", schema: null)!;

        outbox.Columns.Select(column => column.Name).Should().BeEquivalentTo(
            "id", "tenant_id", "type", "partition_key", "envelope", "created_at", "not_before", "attempts", "last_error", "claimed_by",
            "claimed_until", "published_at", "parked_at", "discarded_at");
        outbox.PrimaryKey!.Columns.Select(column => column.Name).Should().Equal("id");
    }

    [Fact]
    public void ContextWithoutTheInterface_MapsNone()
    {
        using var provider = Build<PlainContext>();
        using var context = new PlainContext(Options<PlainContext>(provider), Services(provider));

        var mapped = s_rowTypes.Select(type => context.Model.FindEntityType(type));

        mapped.Should().AllSatisfy(entityType => entityType.Should().BeNull());
    }

    [Fact]
    public void Inbox_IsUniqueOnConsumerAndMessageId()
    {
        using var provider = Build<MessagingContext>();
        using var context = new MessagingContext(Options<MessagingContext>(provider), Services(provider));

        var model = context.Model.GetRelationalModel();

        model.FindTable("yaf_inbox", schema: null)!.Columns.Select(column => column.Name).Should().BeEquivalentTo(
            "consumer", "message_id", "tenant_id", "handled_at");
        model.FindTable("yaf_inbox", schema: null)!.PrimaryKey!.Columns.Select(column => column.Name).Should().Equal("consumer", "message_id");
        model.FindTable("yaf_inbox_dead", schema: null)!.Columns.Select(column => column.Name).Should().BeEquivalentTo(
            "id", "tenant_id", "consumer", "message_id", "type", "reason", "envelope", "delivery_count", "dead_at");
    }

    [Fact]
    public void Rows_AreTenantOwned()
    {
        using var provider = Build<MessagingContext>();
        using var context = new MessagingContext(Options<MessagingContext>(provider), Services(provider));

        var entityTypes = s_rowTypes.Select(type => context.Model.FindEntityType(type)!).ToList();

        s_rowTypes.Should().AllSatisfy(type => type.Should().BeAssignableTo<ITenantOwnedMemento>());
        entityTypes.Should().AllSatisfy(entityType =>
            entityType.GetDeclaredQueryFilters().Select(filter => filter.Key).Should().Equal("tenant"));
        entityTypes.Should().AllSatisfy(entityType =>
            entityType.FindProperty(nameof(ITenantOwnedMemento.TenantId))!.GetColumnName().Should().Be("tenant_id"));
    }

    [Fact]
    public void EveryString_HasAMaxLength()
    {
        using var provider = Build<MessagingContext>();
        using var context = new MessagingContext(Options<MessagingContext>(provider), Services(provider));

        var unbounded = s_rowTypes.SelectMany(type => context.Model.FindEntityType(type)!.GetProperties())
            .Where(property => property.ClrType == typeof(string))
            .Where(property => property.GetMaxLength() is null);

        unbounded.Should().BeEmpty();
    }

    [Fact]
    public void Envelope_IsJsonb()
    {
        using var provider = Build<MessagingContext>();
        using var context = new MessagingContext(Options<MessagingContext>(provider), Services(provider));

        var model = context.Model.GetRelationalModel();

        model.FindTable("yaf_outbox", schema: null)!.FindColumn("envelope")!.StoreType.Should().Be("jsonb");
        model.FindTable("yaf_inbox_dead", schema: null)!.FindColumn("envelope")!.StoreType.Should().Be("text");
    }

    [Fact]
    public void ClaimIndexes_AreDeclared()
    {
        using var provider = Build<MessagingContext>();
        using var context = new MessagingContext(Options<MessagingContext>(provider), Services(provider));

        var indexes = context.Model.GetRelationalModel().FindTable("yaf_outbox", schema: null)!.Indexes
            .Select(index => (Columns: string.Join(",", index.Columns.Select(column => column.Name)), index.Filter, index.IsUnique));

        indexes.Should().BeEquivalentTo(new[]
        {
            (Columns: "published_at,not_before,id", Filter: (string?)"published_at IS NULL", IsUnique: false),
            (Columns: "partition_key", Filter: (string?)"published_at IS NULL", IsUnique: false),
        });
    }

    [Fact]
    public void UseOutbox_ContextWithoutTheInterface_Throws()
    {
        var builder = HostBuilder();
        builder.Services.AddYafDbContext<PlainContext>(options => options.UseNpgsql(UnusedConnection));

        var use = () => builder.AddYafMessaging(messaging => messaging.UseOutbox<PlainContext>());

        use.Should().Throw<InvalidOperationException>().WithMessage($"*{nameof(PlainContext)}*{nameof(IOutboxDbContext)}*");
    }

    [Fact]
    public void UseOutbox_NotTheUnitOfWorkContext_Throws()
    {
        var builder = HostBuilder();
        builder.Services.AddYafDbContext<PlainContext>(options => options.UseNpgsql(UnusedConnection));
        builder.Services.AddYafDbContext<MessagingContext>(options => options.UseNpgsql(UnusedConnection));

        var use = () => builder.AddYafMessaging(messaging => messaging.UseOutbox<MessagingContext>());

        use.Should().Throw<InvalidOperationException>().WithMessage($"*{nameof(MessagingContext)}*{nameof(PlainContext)}*");
    }

    [Fact]
    public void UseInbox_ContextWithoutTheInterface_Throws()
    {
        var builder = HostBuilder();
        builder.Services.AddYafDbContext<PlainContext>(options => options.UseNpgsql(UnusedConnection));

        var use = () => builder.AddYafMessaging(messaging => messaging.UseInbox<PlainContext>());

        use.Should().Throw<InvalidOperationException>().WithMessage($"*{nameof(PlainContext)}*{nameof(IInboxDbContext)}*");
    }

    [Fact]
    public void UseOutboxAndUseInbox_OnTheUnitOfWorkContext_AreAccepted()
    {
        var builder = HostBuilder();
        builder.Services.AddYafDbContext<MessagingContext>(options => options.UseNpgsql(UnusedConnection));

        var use = () => builder.AddYafMessaging(messaging => messaging.UseOutbox<MessagingContext>().UseInbox<MessagingContext>());

        use.Should().NotThrow();
    }

    private static ServicesOnlyBuilder HostBuilder() => new();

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

    private sealed class MessagingContext(DbContextOptions<MessagingContext> options, IYafDbContextServices services)
        : YafDbContext(options, services), IOutboxDbContext, IInboxDbContext
    {
        public DbSet<OutboxRow> Outbox => Set<OutboxRow>();

        public DbSet<InboxRow> Inbox => Set<InboxRow>();

        public DbSet<InboxDeadRow> InboxDead => Set<InboxDeadRow>();

        protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.ApplyYafModel(this);
    }

    private sealed class PlainContext(DbContextOptions<PlainContext> options, IYafDbContextServices services)
        : YafDbContext(options, services)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.ApplyYafModel(this);
    }

    // AddYafMessaging reads only the services; this project references no host builder of Microsoft.Extensions.Hosting.
    private sealed class ServicesOnlyBuilder : IHostApplicationBuilder
    {
        public IDictionary<object, object> Properties => throw new NotSupportedException();

        public IConfigurationManager Configuration => throw new NotSupportedException();

        public IHostEnvironment Environment => throw new NotSupportedException();

        public ILoggingBuilder Logging => throw new NotSupportedException();

        public IMetricsBuilder Metrics => throw new NotSupportedException();

        public IServiceCollection Services { get; } = new ServiceCollection();

        public void ConfigureContainer<TContainerBuilder>(
            IServiceProviderFactory<TContainerBuilder> factory, Action<TContainerBuilder>? configure = null)
            where TContainerBuilder : notnull
            => throw new NotSupportedException();
    }
}
