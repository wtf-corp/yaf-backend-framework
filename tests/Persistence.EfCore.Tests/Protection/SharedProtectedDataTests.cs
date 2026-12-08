using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Persistence.EfCore;
using YAF.Testing;

namespace Persistence.EfCore.Tests.Protection;

// 05 §4 and §6, plan 0024 Q3: protected data needs a tenant, so a host whose context reaches a data class marked [SharedAcrossTenants] with
// protected fields fails its startup check protected-data, naming the class. Npgsql over a connection string that is never opened: no test
// reaches a database. The host gets generated keys of the encryption and lookup rings, which a context with protected data requires. A host
// that starts then creates its context and adds a row, which builds the model; the tests create the fixtures, which CA1812 sees.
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

    // A host without the hosting package: the configuration and the context's registrations, validated as a host's start validates them.
    private static async Task StartAsync<TContext>(Func<DbContextOptions<TContext>, IYafDbContextServices, TContext> create, object row)
        where TContext : YafDbContext
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(
        [
            KeyValuePair.Create<string, string?>("Encryption:Keys:encryption:test", Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))),
            KeyValuePair.Create<string, string?>("Encryption:Current:encryption", "test"),
            KeyValuePair.Create<string, string?>("Encryption:Keys:lookup:test", Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))),
            KeyValuePair.Create<string, string?>("Encryption:Current:lookup", "test"),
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
    }

    // The clear lengths the protected string and byte[] members of IContactMemento need (05 §2).
    private static void ConfigureContact<TData>(ModelBuilder modelBuilder)
        where TData : class, IContactMemento
        => modelBuilder.Entity<TData>(contact =>
        {
            contact.Property<string>(nameof(ContactData.NoteProtected)).HasMaxLength(100);
            contact.Property<string>(nameof(ContactData.PhotoProtected)).HasMaxLength(1000);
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
