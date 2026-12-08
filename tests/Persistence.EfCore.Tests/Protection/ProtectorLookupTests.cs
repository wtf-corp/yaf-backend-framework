using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Context;
using YAF.Application.Security.Protection;
using YAF.Core.Ids;
using YAF.Persistence.EfCore;
using YAF.Persistence.EfCore.Protection;
using YAF.Testing;

namespace Persistence.EfCore.Tests.Protection;

// 05 §6 (read models): the read-model helpers find a query's protector through two private fields of EF Core,
// EntityQueryProvider._queryCompiler and QueryCompiler._queryContextFactory. These tests pin them, so an EF Core upgrade that renames or
// removes either fails here, not at run time. The owner accepted the lookup on 2026-12-08 because it fails closed, and will reconsider it
// before 1.0 (plan 0024, Q2). Npgsql over a connection string that is never opened builds the queries; no database is needed.
public sealed class ProtectorLookupTests
{
    [Fact]
    public void ProtectorOf_QueryOfAProtectedContext_FindsItsProtector()
    {
        // The fake stands in for YAF's protector, which needs a key ring; the registration keeps a protector registered before it.
        using var provider = Provider<ProtectedContext>(services => services.AddScoped<IFieldProtector>(_ => new FakeFieldProtector()));
        using var scope = provider.CreateScope();
        using var context = new ProtectedContext(Options<ProtectedContext>(scope),
            scope.ServiceProvider.GetRequiredService<IYafDbContextServices>());

        var protector = UnprotectedQueryableExtensions.ProtectorOf(context.Contacts.AsQueryable().Provider);

        protector.Should().BeSameAs(scope.ServiceProvider.GetRequiredService<IFieldProtector>());
    }

    [Fact]
    public void ProtectorOf_QueryOfAContextWithoutProtector_ThrowsNamingTheContext()
    {
        using var provider = Provider<PlainContext>();
        using var scope = provider.CreateScope();
        using var context = new PlainContext(Options<PlainContext>(scope),
            scope.ServiceProvider.GetRequiredService<IYafDbContextServices>());

        var act = () => UnprotectedQueryableExtensions.ProtectorOf(context.Set<ContactData>().AsQueryable().Provider);

        act.Should().Throw<InvalidOperationException>().WithMessage($"{nameof(PlainContext)} has no {nameof(IFieldProtector)}*");
    }

    [Fact]
    public void ProtectorOf_NotAnEfQuery_Throws()
    {
        var act = () => UnprotectedQueryableExtensions.ProtectorOf(Array.Empty<ContactData>().AsQueryable().Provider);

        act.Should().Throw<InvalidOperationException>().WithMessage($"*not an EF Core query of a {nameof(YafDbContext)}*");
    }

    private static ServiceProvider Provider<TContext>(Action<IServiceCollection>? configure = null)
        where TContext : YafDbContext
    {
        var services = new ServiceCollection();
        services.AddSingleton<IExecutionContextAccessor>(FakeExecutionContext.ForUser(UserId.New(), TenantId.New()));
        services.AddSingleton(new TestClock().TimeProvider);
        configure?.Invoke(services);
        services.AddYafDbContext<TContext>(options => options.UseNpgsql("Host=localhost;Database=unused"));
        return services.BuildServiceProvider();
    }

    private static DbContextOptions<TContext> Options<TContext>(IServiceScope scope)
        where TContext : DbContext
        => scope.ServiceProvider.GetRequiredService<DbContextOptions<TContext>>();

    // A DbSet property that reaches a data class with protected fields gives the context its protector (ProtectionRegistration).
    private sealed class ProtectedContext(DbContextOptions<ProtectedContext> options, IYafDbContextServices services)
        : YafDbContext(options, services)
    {
        public DbSet<ContactData> Contacts => Set<ContactData>();

        protected override void OnModelCreating(ModelBuilder modelBuilder) => Configure(modelBuilder, this);
    }

    private sealed class PlainContext(DbContextOptions<PlainContext> options, IYafDbContextServices services) : YafDbContext(options, services)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder) => Configure(modelBuilder, this);
    }

    private static void Configure(ModelBuilder modelBuilder, YafDbContext context)
    {
        modelBuilder.Entity<ContactData>(contact =>
        {
            contact.Property(data => data.NoteProtected).HasMaxLength(100);
            contact.Property(data => data.PhotoProtected).HasMaxLength(1000);
        });
        modelBuilder.ApplyYafModel(context);
    }
}
