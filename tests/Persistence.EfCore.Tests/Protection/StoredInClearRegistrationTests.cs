using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Context;
using YAF.Application.Security.Protection;
using YAF.Core.Classification;
using YAF.Core.Ids;
using YAF.Domain.Mementos;
using YAF.Persistence.EfCore;
using YAF.Persistence.EfCore.Audit;
using YAF.Persistence.EfCore.Protection;
using YAF.Testing;

namespace Persistence.EfCore.Tests.Protection;

// 05 §6 and §7, 11 §2 (plan 0025, T5): the audit trail seals a personal member stored in clear with the field protector, so a context that
// implements IAuditDbContext and reaches an audited data class with a [StoredInClear] member gets one and the encryption and lookup rings,
// also with no protected field; it gets no re-encryption, as the audit's values are never rewritten. A context without the audit gets none.
// The registrations are read; the contexts are never created.
public sealed class StoredInClearRegistrationTests
{
    [Fact]
    public void ClearMemberData_HasNoProtectedFields()
    {
        new MemberData().Should().NotBeAssignableTo<IProtectedData>();
        new UnauditedMemberData().Should().NotBeAssignableTo<IProtectedData>();
    }

    [Fact]
    public void AuditedContextWithOnlyStoredInClearMembers_GetsAProtector()
    {
        var services = Services<AuditedClearContext>();

        services.Should().Contain(descriptor => descriptor.ServiceType == typeof(IFieldProtector));
        services.Should().NotContain(descriptor => descriptor.ServiceType == typeof(IReEncryption));
        Purposes(services).Should().Contain([KeyPurposes.Encryption, KeyPurposes.Lookup]);
    }

    [Fact]
    public void PlainContextWithStoredInClearMembers_GetsNone()
    {
        var services = Services<PlainClearContext>();

        services.Should().NotContain(descriptor => descriptor.ServiceType == typeof(IFieldProtector));
        Purposes(services).Should().NotContain([KeyPurposes.Encryption, KeyPurposes.Lookup]);
    }

    [Fact]
    public void AuditedContextWithNotAuditedClearMembers_GetsNone()
    {
        var services = Services<NotAuditedClearContext>();

        services.Should().NotContain(descriptor => descriptor.ServiceType == typeof(IFieldProtector));
    }

    // A class marked [Audited] that is no aggregate or child data class is audited as the interceptor decides it (#1392 item 2).
    [Fact]
    public void AuditedContextWithAuditedClassClearMembers_GetsAProtector()
    {
        new ContactRow().Should().NotBeAssignableTo<IProtectedData>();
        var services = Services<AuditedClassClearContext>();

        services.Should().Contain(descriptor => descriptor.ServiceType == typeof(IFieldProtector));
        services.Should().NotContain(descriptor => descriptor.ServiceType == typeof(IReEncryption));
        Purposes(services).Should().Contain([KeyPurposes.Encryption, KeyPurposes.Lookup]);
    }

    [Fact]
    public void PlainContextWithAuditedClassClearMembers_GetsNone()
    {
        var services = Services<PlainAuditedClassClearContext>();

        services.Should().NotContain(descriptor => descriptor.ServiceType == typeof(IFieldProtector));
        Purposes(services).Should().NotContain([KeyPurposes.Encryption, KeyPurposes.Lookup]);
    }

    private static ServiceCollection Services<TContext>()
        where TContext : YafDbContext
    {
        var services = new ServiceCollection();
        services.AddSingleton<IExecutionContextAccessor>(FakeExecutionContext.ForUser(UserId.New(), TenantId.New()));
        services.AddSingleton(new TestClock().TimeProvider);
        services.AddYafDbContext<TContext>(options => options.UseNpgsql("Host=localhost;Database=unused"));
        return services;
    }

    // The key purposes recorded, read from the registered instances alone: the contexts are abstract.
    private static IReadOnlyList<string> Purposes(ServiceCollection services)
    {
        IServiceCollection instances = new ServiceCollection();
        foreach (var descriptor in services.Where(descriptor => descriptor.ImplementationInstance is not null))
        {
            instances.Add(descriptor);
        }

        using var provider = instances.BuildServiceProvider();
        return provider.GetYafKeyPurposes();
    }

    private abstract class AuditedContext<TContext>(DbContextOptions<TContext> options, IYafDbContextServices services)
        : YafDbContext(options, services), IAuditDbContext
        where TContext : YafDbContext
    {
        public DbSet<AuditRow> AuditRows => Set<AuditRow>();

        public DbSet<AuditSealRow> AuditSeals => Set<AuditSealRow>();

        public DbSet<AuditCheckpointRow> AuditCheckpoints => Set<AuditCheckpointRow>();

        public DbSet<AuditAnchorRow> AuditAnchors => Set<AuditAnchorRow>();
    }

    private abstract class AuditedClearContext(DbContextOptions<AuditedClearContext> options, IYafDbContextServices services)
        : AuditedContext<AuditedClearContext>(options, services)
    {
        public DbSet<MemberData> Members => Set<MemberData>();
    }

    private abstract class PlainClearContext(DbContextOptions<PlainClearContext> options, IYafDbContextServices services)
        : YafDbContext(options, services)
    {
        public DbSet<MemberData> Members => Set<MemberData>();
    }

    private abstract class NotAuditedClearContext(DbContextOptions<NotAuditedClearContext> options, IYafDbContextServices services)
        : AuditedContext<NotAuditedClearContext>(options, services)
    {
        public DbSet<UnauditedMemberData> Members => Set<UnauditedMemberData>();
    }

    private abstract class AuditedClassClearContext(DbContextOptions<AuditedClassClearContext> options, IYafDbContextServices services)
        : AuditedContext<AuditedClassClearContext>(options, services)
    {
        public DbSet<ContactRow> Contacts => Set<ContactRow>();
    }

    private abstract class PlainAuditedClassClearContext(DbContextOptions<PlainAuditedClassClearContext> options, IYafDbContextServices services)
        : YafDbContext(options, services)
    {
        public DbSet<ContactRow> Contacts => Set<ContactRow>();
    }
}

// A personal member stored in clear and no protected member: the generator makes no IProtectedData of its data classes.
[NoDataSubject("a test fixture's synthetic member, not one person's data")]
internal interface IClearMemberMemento : IAggregateMemento
{
    [PersonalData(PersonalDataCategory.Contact)]
    [StoredInClear("the test model keeps a personal member in clear")]
    string Email { get; set; }
}

[MementoData]
internal sealed partial class MemberData : IClearMemberMemento;

[NotAudited("test fixture")]
[MementoData]
internal sealed partial class UnauditedMemberData : IClearMemberMemento;

// A memento of an entity that is no aggregate, with a personal member stored in clear.
[NoDataSubject("a test fixture's synthetic member, not one person's data")]
internal interface IClearContactMemento : IEntityMemento
{
    [PersonalData(PersonalDataCategory.Contact)]
    [StoredInClear("the test model keeps a personal member in clear")]
    string Email { get; set; }
}

// Marked [Audited], and no aggregate or child data class.
[Audited]
internal sealed class ContactRow : IClearContactMemento
{
    public Guid Id { get; set; }

    public string Email { get; set; } = "";
}
