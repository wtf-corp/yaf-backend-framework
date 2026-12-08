using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Persistence.EfCore.Tests.Protection;
using YAF.Application.UnitOfWork;
using YAF.Persistence.EfCore;
using YAF.Persistence.EfCore.Audit;
using YAF.Persistence.EfCore.Events;
using YAF.Persistence.EfCore.Protection;

namespace Persistence.EfCore.Tests.Context;

// 05 §5, plan 0024 Q8 (a): a service with two contexts designates one, the first registered, which is the unit-of-work context, and the
// framework tables live there. AddYafDbContext refuses a later context that holds protected data or implements a framework-table interface,
// naming both, whatever the first context holds; a plain later context is accepted.
// The contexts are only registered, never created, so they are abstract: no model is built and no database is reached.
public sealed class SeveralContextsTests
{
    private const string UnusedConnection = "Host=localhost;Database=unused";

    [Fact]
    public void SecondContextWithProtectedData_IsRefusedNamingBoth()
    {
        var services = Registered<DesignatedContext>();

        var act = () => services.AddYafDbContext<SecondContactContext>(options => options.UseNpgsql(UnusedConnection));

        act.Should().Throw<InvalidOperationException>()
            .WithMessage($"*{nameof(SecondContactContext)}*{nameof(DesignatedContext)}*");
    }

    [Fact]
    public void SecondAuditContext_IsRefused()
    {
        var services = Registered<DesignatedContext>();

        var act = () => services.AddYafDbContext<SecondAuditContext>(options => options.UseNpgsql(UnusedConnection));

        act.Should().Throw<InvalidOperationException>()
            .WithMessage($"*{nameof(SecondAuditContext)}*{nameof(IAuditDbContext)}*{nameof(DesignatedContext)}*");
    }

    [Fact]
    public void SecondSecurityEventsContext_IsRefused()
    {
        var services = Registered<DesignatedContext>();

        var act = () => services.AddYafDbContext<SecondSecurityEventsContext>(options => options.UseNpgsql(UnusedConnection));

        act.Should().Throw<InvalidOperationException>()
            .WithMessage($"*{nameof(SecondSecurityEventsContext)}*{nameof(ISecurityEventsDbContext)}*{nameof(DesignatedContext)}*");
    }

    [Fact]
    public void SecondBusinessEventsContext_IsRefused()
    {
        var services = Registered<DesignatedContext>();

        var act = () => services.AddYafDbContext<SecondBusinessEventsContext>(options => options.UseNpgsql(UnusedConnection));

        act.Should().Throw<InvalidOperationException>()
            .WithMessage($"*{nameof(SecondBusinessEventsContext)}*{nameof(IBusinessEventsDbContext)}*{nameof(DesignatedContext)}*");
    }

    [Fact]
    public void SecondSubjectKeysContext_IsRefused()
    {
        var services = Registered<DesignatedContext>();

        var act = () => services.AddYafDbContext<SecondSubjectKeysContext>(options => options.UseNpgsql(UnusedConnection));

        act.Should().Throw<InvalidOperationException>()
            .WithMessage($"*{nameof(SecondSubjectKeysContext)}*{nameof(ISubjectKeysDbContext)}*{nameof(DesignatedContext)}*");
    }

    [Fact]
    public void ContextWithYafTablesAfterPlainContext_IsRefusedNamingBoth()
    {
        var services = Registered<PlainContext>();

        var act = () => services.AddYafDbContext<DesignatedContext>(options => options.UseNpgsql(UnusedConnection));

        act.Should().Throw<InvalidOperationException>()
            .WithMessage($"*{nameof(DesignatedContext)}*{nameof(PlainContext)}*");
    }

    [Theory]
    [InlineData(nameof(SecondContactContext))]
    [InlineData(nameof(SecondSecurityEventsContext))]
    [InlineData(nameof(SecondBusinessEventsContext))]
    [InlineData(nameof(SecondSubjectKeysContext))]
    public void ContextWithOtherYafTableAfterAuditContext_IsRefusedNamingBoth(string second)
    {
        var services = Registered<SecondAuditContext>();
        Action register = second switch
        {
            nameof(SecondContactContext) => () => Register<SecondContactContext>(services),
            nameof(SecondSecurityEventsContext) => () => Register<SecondSecurityEventsContext>(services),
            nameof(SecondBusinessEventsContext) => () => Register<SecondBusinessEventsContext>(services),
            _ => () => Register<SecondSubjectKeysContext>(services),
        };

        register.Should().Throw<InvalidOperationException>().WithMessage($"*{second}*{nameof(SecondAuditContext)}*");
    }

    [Fact]
    public void SecondPlainContext_IsAccepted()
    {
        var services = Registered<DesignatedContext>();

        var act = () => services.AddYafDbContext<PlainContext>(options => options.UseNpgsql(UnusedConnection));

        act.Should().NotThrow();
        services.Should().ContainSingle(descriptor => descriptor.ServiceType == typeof(PlainContext));
        services.Single(descriptor => descriptor.ServiceType == typeof(IUnitOfWork)).ImplementationType!.GetGenericArguments()
            .Should().Equal(typeof(DesignatedContext));
    }

    private static ServiceCollection Registered<TContext>()
        where TContext : YafDbContext
    {
        var services = new ServiceCollection();
        Register<TContext>(services);
        return services;
    }

    private static void Register<TContext>(ServiceCollection services)
        where TContext : YafDbContext
        => services.AddYafDbContext<TContext>(options => options.UseNpgsql(UnusedConnection));

    // The designated context: protected data and every framework table.
    private abstract class DesignatedContext(DbContextOptions<DesignatedContext> options, IYafDbContextServices services)
        : YafDbContext(options, services), IAuditDbContext, ISecurityEventsDbContext, IBusinessEventsDbContext, ISubjectKeysDbContext
    {
        public DbSet<ContactData> Contacts => Set<ContactData>();

        public DbSet<AuditRow> AuditRows => Set<AuditRow>();

        public DbSet<AuditSealRow> AuditSeals => Set<AuditSealRow>();

        public DbSet<AuditCheckpointRow> AuditCheckpoints => Set<AuditCheckpointRow>();

        public DbSet<AuditAnchorRow> AuditAnchors => Set<AuditAnchorRow>();

        public DbSet<SecurityEventRow> SecurityEvents => Set<SecurityEventRow>();

        public DbSet<BusinessEventRow> BusinessEvents => Set<BusinessEventRow>();

        public DbSet<SubjectKeyRow> SubjectKeys => Set<SubjectKeyRow>();
    }

    private abstract class SecondContactContext(DbContextOptions<SecondContactContext> options, IYafDbContextServices services)
        : YafDbContext(options, services)
    {
        public DbSet<ContactData> Contacts => Set<ContactData>();
    }

    private abstract class SecondAuditContext(DbContextOptions<SecondAuditContext> options, IYafDbContextServices services)
        : YafDbContext(options, services), IAuditDbContext
    {
        public DbSet<AuditRow> AuditRows => Set<AuditRow>();

        public DbSet<AuditSealRow> AuditSeals => Set<AuditSealRow>();

        public DbSet<AuditCheckpointRow> AuditCheckpoints => Set<AuditCheckpointRow>();

        public DbSet<AuditAnchorRow> AuditAnchors => Set<AuditAnchorRow>();
    }

    private abstract class SecondSecurityEventsContext(DbContextOptions<SecondSecurityEventsContext> options, IYafDbContextServices services)
        : YafDbContext(options, services), ISecurityEventsDbContext
    {
        public DbSet<SecurityEventRow> SecurityEvents => Set<SecurityEventRow>();
    }

    private abstract class SecondBusinessEventsContext(DbContextOptions<SecondBusinessEventsContext> options, IYafDbContextServices services)
        : YafDbContext(options, services), IBusinessEventsDbContext
    {
        public DbSet<BusinessEventRow> BusinessEvents => Set<BusinessEventRow>();
    }

    private abstract class SecondSubjectKeysContext(DbContextOptions<SecondSubjectKeysContext> options, IYafDbContextServices services)
        : YafDbContext(options, services), ISubjectKeysDbContext
    {
        public DbSet<SubjectKeyRow> SubjectKeys => Set<SubjectKeyRow>();
    }

    private abstract class PlainContext(DbContextOptions<PlainContext> options, IYafDbContextServices services)
        : YafDbContext(options, services);
}
