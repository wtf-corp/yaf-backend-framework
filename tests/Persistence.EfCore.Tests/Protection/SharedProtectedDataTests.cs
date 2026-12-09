using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using YAF.Application.Configuration;
using YAF.Application.Context;
using YAF.Application.Security;
using YAF.Core.Classification;
using YAF.Core.Ids;
using YAF.Domain.Mementos;
using YAF.Persistence.EfCore;
using YAF.Testing;

namespace Persistence.EfCore.Tests.Protection;

// 05 §4 and §6, plan 0024 Q3: protected data needs a tenant, so a host whose context reaches a data class marked [SharedAcrossTenants] with
// protected fields fails its startup check protected-data, naming the class. Npgsql over a connection string that is never opened: no test
// reaches a database. The host gets generated keys of the encryption and lookup rings, which a context with protected data requires. A host
// that starts then creates its context and adds a row, which builds the model; the tests create the fixtures, which CA1812 sees. Plan 0024 Q7
// (a): a shared class that declares ProtectedData = true starts when all its protected fields use the key ring, in every environment, as a
// design choice, not an unsafe option.
public sealed class SharedProtectedDataTests
{
    [Fact]
    public async Task Start_ProtectedClassSharedAcrossTenants_FailsNamingIt()
    {
        var start = () => StartAsync<SharedContactContext>(
            (options, services) => new SharedContactContext(options, services), new SharedContactData());

        (await start.Should().ThrowAsync<OptionsValidationException>())
            .WithMessage($"*protected-data*{nameof(SharedContactData)}*protected data needs a tenant*");
    }

    [Fact]
    public async Task Start_SharedClassDeclaresProtectedData_KeyRingFieldsOnly_Starts()
    {
        var start = () => StartAsync<RateSourceContext>(
            (options, services) => new RateSourceContext(options, services), new RateSourceData());

        await start.Should().NotThrowAsync();
    }

    [Fact]
    public async Task Start_DeclaredClassWithSubjectKeyField_StillFails()
    {
        var start = () => StartAsync<DeclaredContactContext>(
            (options, services) => new DeclaredContactContext(options, services), new DeclaredContactData());

        (await start.Should().ThrowAsync<OptionsValidationException>())
            .WithMessage($"*protected-data*{nameof(DeclaredContactData)}*data subject's key*");
    }

    // Not an unsafe option: it registers no switch beyond those of a tenant-owned context, and a Production host starts without recording
    // config.insecure_flag.
    [Fact]
    public async Task Production_DeclaredClass_Starts()
    {
        var recorder = new RecordingSecurityEvents();
        IReadOnlyList<string> tenantOwnedSwitches = [];
        IReadOnlyList<string> switches = [];
        await StartAsync<ContactContext>(
            (options, services) => new ContactContext(options, services),
            new ContactData(),
            inspect: host => tenantOwnedSwitches = [.. host.GetRequiredService<UnsafeOptionsRegistry>().Entries.Keys]);

        await StartAsync<RateSourceContext>(
            (options, services) => new RateSourceContext(options, services),
            new RateSourceData(),
            services => services
                .AddSingleton<IHostEnvironment>(new ProductionEnvironment())
                .AddSingleton<ISecurityEventRecorder>(recorder),
            host => switches = [.. host.GetRequiredService<UnsafeOptionsRegistry>().Entries.Keys]);

        switches.Should().Equal(tenantOwnedSwitches);
        recorder.Types.Should().NotContain(SecurityEventTypes.ConfigInsecureFlag);
    }

    [Fact]
    public async Task Start_SharedClassWithoutProtectedFields_Starts()
    {
        var start = () => StartAsync<SharedNoteContext>(
            (options, services) => new SharedNoteContext(options, services), new NoteData());

        await start.Should().NotThrowAsync();
    }

    [Fact]
    public async Task Start_TenantOwnedProtectedClass_Starts()
    {
        var start = () => StartAsync<ContactContext>(
            (options, services) => new ContactContext(options, services), new ContactData());

        await start.Should().NotThrowAsync();
    }

    // Plan 0025, T1 (deviation 1): the classes with protected fields in an aggregate's graph declare ProtectedData = true exactly when the
    // aggregate's data class does. The repository seals the whole graph under the root's tenant; the read-model helpers and re-encryption
    // read each class's own declaration.
    [Fact]
    public async Task Start_DeclaredChildUnderTenantOwnedRoot_FailsNamingBoth()
    {
        var start = () => StartAsync<GraphContext<VaultData>>(
            (options, services) => new GraphContext<VaultData>(options, services), new VaultData { SecretsRows = { new VaultSecretData() } });

        (await start.Should().ThrowAsync<OptionsValidationException>())
            .WithMessage($"*protected-data*{nameof(VaultData)}*{nameof(VaultSecretData)}*drop its declaration*");
    }

    [Fact]
    public async Task Start_DeclaredRootWithTenantOwnedProtectedChild_Fails()
    {
        var start = () => StartAsync<GraphContext<FeedData>>(
            (options, services) => new GraphContext<FeedData>(options, services), new FeedData { CredentialsRows = { new FeedCredentialData() } });

        (await start.Should().ThrowAsync<OptionsValidationException>())
            .WithMessage($"*protected-data*{nameof(FeedData)}*{nameof(FeedCredentialData)}*tenant-owned*move its protected fields*");
    }

    // Plan 0026, T1: the fourth shape of the graph rule, a declaring aggregate over a child with protected fields that neither declares
    // protected data nor is tenant-owned.
    [Fact]
    public async Task Start_DeclaredRootWithUndeclaredProtectedChild_Fails()
    {
        var start = () => StartAsync<GraphContext<MirrorData>>(
            (options, services) => new GraphContext<MirrorData>(options, services), new MirrorData { TokensRows = { new MirrorTokenData() } });

        (await start.Should().ThrowAsync<OptionsValidationException>())
            .WithMessage($"*protected-data*{nameof(MirrorData)}*{nameof(MirrorTokenData)}*does not declare it*");
    }

    [Fact]
    public async Task Start_SharedRootWithoutDeclarationOverDeclaredChild_Fails()
    {
        var start = () => StartAsync<GraphContext<CatalogueData>>(
            (options, services) => new GraphContext<CatalogueData>(options, services), new CatalogueData { KeysRows = { new CatalogueKeyData() } });

        (await start.Should().ThrowAsync<OptionsValidationException>())
            .WithMessage($"*protected-data*{nameof(CatalogueData)}*{nameof(CatalogueKeyData)}*declare*on {typeof(CatalogueData).FullName} too*");
    }

    [Fact]
    public async Task Start_DeclaredRootAndDeclaredChild_Starts()
    {
        var start = () => StartAsync<GraphContext<ProviderData>>(
            (options, services) => new GraphContext<ProviderData>(options, services), new ProviderData { KeysRows = { new ProviderKeyData() } });

        await start.Should().NotThrowAsync();
    }

    // A host without the hosting package: the configuration and the context's registrations, validated as a host's start validates them.
    private static async Task StartAsync<TContext>(
        Func<DbContextOptions<TContext>, IYafDbContextServices, TContext> create,
        object row,
        Action<IServiceCollection>? configure = null,
        Action<IServiceProvider>? inspect = null)
        where TContext : YafDbContext
    {
        var services = new ServiceCollection();
        configure?.Invoke(services);
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(
        [
            KeyValuePair.Create<string, string?>("Encryption:Keys:encryption:test", Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))),
            KeyValuePair.Create<string, string?>("Encryption:Current:encryption", "test"),
            KeyValuePair.Create<string, string?>("Encryption:Keys:lookup:test", Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))),
            KeyValuePair.Create<string, string?>("Encryption:Current:lookup", "test"),
            KeyValuePair.Create<string, string?>("Redaction:Hmac:Key", Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))),
            KeyValuePair.Create<string, string?>("Redaction:Hmac:KeyId", "1"),
        ]).Build());
        services.AddSingleton<IExecutionContextAccessor>(FakeExecutionContext.ForUser(UserId.New(), TenantId.New()));
        services.AddSingleton(new TestClock().TimeProvider);
        services.AddYafDbContext<TContext>(options => options.UseNpgsql("Host=localhost;Database=unused"));
        var host = services.BuildServiceProvider();
        await using var disposal = host.ConfigureAwait(false);
        foreach (var validator in host.GetServices<IAsyncStartupValidator>())
        {
            await validator.ValidateAsync(TestContext.Current.CancellationToken).ConfigureAwait(false);
        }

        using var scope = host.CreateScope();
        using var context = create(
            scope.ServiceProvider.GetRequiredService<DbContextOptions<TContext>>(),
            scope.ServiceProvider.GetRequiredService<IYafDbContextServices>());
        context.Add(row);
        inspect?.Invoke(host);
    }

    // The clear lengths the protected string and byte[] members of IContactMemento need (05 §2).
    private static void ConfigureContact<TData>(ModelBuilder modelBuilder)
        where TData : class, IContactMemento
        => modelBuilder.Entity<TData>(contact =>
        {
            contact.Property<string>(nameof(ContactData.NoteProtected)).HasMaxLength(100);
            contact.Property<string>(nameof(ContactData.PhotoProtected)).HasMaxLength(1000);
        });

    // The clear lengths the protected string members of IRateSourceMemento need (05 §2).
    private static void ConfigureRateSource(ModelBuilder modelBuilder)
        => modelBuilder.Entity<RateSourceData>(source =>
        {
            source.Property<string>(nameof(RateSourceData.ApiTokenProtected)).HasMaxLength(100);
            source.Property<string>(nameof(RateSourceData.ContactEmailProtected)).HasMaxLength(100);
        });

    [SharedAcrossTenants("test fixture")]
    private sealed class NoteData
    {
        public Guid Id { get; set; }
    }

    private sealed class SharedContactContext(DbContextOptions<SharedContactContext> options, IYafDbContextServices services)
        : YafDbContext(options, services)
    {
        public DbSet<SharedContactData> Contacts => Set<SharedContactData>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            ConfigureContact<SharedContactData>(modelBuilder);
            modelBuilder.ApplyYafModel(this);
        }
    }

    private sealed class SharedNoteContext(DbContextOptions<SharedNoteContext> options, IYafDbContextServices services)
        : YafDbContext(options, services)
    {
        public DbSet<NoteData> Notes => Set<NoteData>();

        protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.ApplyYafModel(this);
    }

    private sealed class RateSourceContext(DbContextOptions<RateSourceContext> options, IYafDbContextServices services)
        : YafDbContext(options, services)
    {
        public DbSet<RateSourceData> Sources => Set<RateSourceData>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            ConfigureRateSource(modelBuilder);
            modelBuilder.ApplyYafModel(this);
        }
    }

    private sealed class DeclaredContactContext(DbContextOptions<DeclaredContactContext> options, IYafDbContextServices services)
        : YafDbContext(options, services)
    {
        public DbSet<DeclaredContactData> Contacts => Set<DeclaredContactData>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            ConfigureContact<DeclaredContactData>(modelBuilder);
            modelBuilder.ApplyYafModel(this);
        }
    }

    // A context with one set of an aggregate data class and the child data class its graph reaches; every string column gets a length
    // (05 §2).
    private sealed class GraphContext<TData>(DbContextOptions<GraphContext<TData>> options, IYafDbContextServices services)
        : YafDbContext(options, services)
        where TData : class
    {
        public DbSet<TData> Roots => Set<TData>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            foreach (var property in modelBuilder.Model.GetEntityTypes()
                .SelectMany(type => type.GetDeclaredProperties())
                .Where(property => property.ClrType == typeof(string)))
            {
                property.SetMaxLength(100);
            }

            modelBuilder.ApplyYafModel(this);
        }
    }

    private sealed class ProductionEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Production;

        public string ApplicationName { get; set; } = "test";

        public string ContentRootPath { get; set; } = string.Empty;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private sealed class RecordingSecurityEvents : ISecurityEventRecorder
    {
        public List<string> Types { get; } = [];

        public void Record(SecurityEvent securityEvent) => Types.Add(securityEvent.Type);
    }

    private sealed class ContactContext(DbContextOptions<ContactContext> options, IYafDbContextServices services)
        : YafDbContext(options, services)
    {
        public DbSet<ContactData> Contacts => Set<ContactData>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            ConfigureContact<ContactData>(modelBuilder);
            modelBuilder.ApplyYafModel(this);
        }
    }
}

// The protected data class of ContactData, marked shared: protected data without a tenant.
[SharedAcrossTenants("test fixture")]
[MementoData]
internal sealed partial class SharedContactData : IContactMemento;

// Credentials of an exchange-rate service, cached for every tenant: key-ring fields only ([SecretData], and personal data of a memento that
// names no data subject).
[NoDataSubject("the contact belongs to the rate provider, not to one person")]
internal interface IRateSourceMemento : IAggregateMemento
{
    [SecretData]
    string ApiToken { get; set; }

    [PersonalData(PersonalDataCategory.Contact)]
    string ContactEmail { get; set; }
}

// Declared, with key-ring fields only.
[SharedAcrossTenants("Exchange rates are cached from another service for every tenant.", ProtectedData = true)]
[MementoData]
internal sealed partial class RateSourceData : IRateSourceMemento;

// Declared, but its fields are protected with a data subject's key, which belongs to a tenant.
[SharedAcrossTenants("test fixture", ProtectedData = true)]
[MementoData]
internal sealed partial class DeclaredContactData : IContactMemento;

// Plan 0025, T1: four graphs of an aggregate data class with one child data class that has a [SecretData] member.
internal interface IVaultMemento : IAggregateMemento
{
    [PublicData]
    string Name { get; set; }

    IList<IVaultSecretMemento> Secrets { get; }
}

internal interface IVaultSecretMemento : IOwnedEntityMemento
{
    [SecretData]
    string Token { get; set; }
}

// Tenant-owned, over a child that declares protected data.
[MementoData]
internal sealed partial class VaultData : IVaultMemento;

[SharedAcrossTenants("test fixture", ProtectedData = true)]
[MementoData]
internal sealed partial class VaultSecretData : IVaultSecretMemento;

internal interface IFeedMemento : IAggregateMemento
{
    [PublicData]
    string Name { get; set; }

    IList<IFeedCredentialMemento> Credentials { get; }
}

// A child that is tenant-owned in its own right.
internal interface IFeedCredentialMemento : IOwnedEntityMemento, ITenantOwnedMemento
{
    [SecretData]
    string Token { get; set; }
}

// Declares protected data, over a tenant-owned child with a protected member.
[SharedAcrossTenants("test fixture", ProtectedData = true)]
[MementoData]
internal sealed partial class FeedData : IFeedMemento;

[MementoData]
internal sealed partial class FeedCredentialData : IFeedCredentialMemento;

internal interface IMirrorMemento : IAggregateMemento
{
    [PublicData]
    string Name { get; set; }

    IList<IMirrorTokenMemento> Tokens { get; }
}

internal interface IMirrorTokenMemento : IOwnedEntityMemento
{
    [SecretData]
    string Token { get; set; }
}

// Declares protected data, over a child with a protected member that does not declare it and is not tenant-owned.
[SharedAcrossTenants("test fixture", ProtectedData = true)]
[MementoData]
internal sealed partial class MirrorData : IMirrorMemento;

[MementoData]
internal sealed partial class MirrorTokenData : IMirrorTokenMemento;

internal interface ICatalogueMemento : IAggregateMemento
{
    [PublicData]
    string Name { get; set; }

    IList<ICatalogueKeyMemento> Keys { get; }
}

internal interface ICatalogueKeyMemento : IOwnedEntityMemento
{
    [SecretData]
    string Token { get; set; }
}

// Shared, without protected fields of its own and without the declaration, over a child that declares protected data.
[SharedAcrossTenants("test fixture")]
[MementoData]
internal sealed partial class CatalogueData : ICatalogueMemento;

[SharedAcrossTenants("test fixture", ProtectedData = true)]
[MementoData]
internal sealed partial class CatalogueKeyData : ICatalogueKeyMemento;

internal interface IProviderMemento : IAggregateMemento
{
    [PublicData]
    string Name { get; set; }

    IList<IProviderKeyMemento> Keys { get; }
}

internal interface IProviderKeyMemento : IOwnedEntityMemento
{
    [SecretData]
    string Token { get; set; }
}

// Declares protected data, as its child does.
[SharedAcrossTenants("test fixture", ProtectedData = true)]
[MementoData]
internal sealed partial class ProviderData : IProviderMemento;

[SharedAcrossTenants("test fixture", ProtectedData = true)]
[MementoData]
internal sealed partial class ProviderKeyData : IProviderKeyMemento;
