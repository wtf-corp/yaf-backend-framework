using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Persistence.EfCore;
using YAF.Testing;

namespace Persistence.EfCore.Tests.Protection;

// 05 §2 and §6: each …Protected column has the length of its member's longest yaf1 value, 40 + ⌈4 × (B + 28) / 3⌉ for a clear value of at
// most B UTF-8 bytes; each …Hash column has length 80; the clear property is no column. A string or byte[] member takes its clear length
// from the app's HasMaxLength on the …Protected property. Npgsql over a connection string that is never opened builds the models.
public sealed class ProtectedColumnTests
{
    [Fact]
    public void ProtectedEmailAddress_MapsCiphertextWithLength1094AndNoClearColumn()
    {
        var contact = Contact();

        contact.FindProperty(nameof(ContactData.EmailProtected))!.GetMaxLength().Should().Be(1094);
        contact.FindProperty(nameof(ContactData.Email)).Should().BeNull();
    }

    [Fact]
    public void ProtectedString_HasMaxLength100_GetsTheCiphertextLength478()
    {
        var contact = Contact();

        contact.FindProperty(nameof(ContactData.NoteProtected))!.GetMaxLength().Should().Be(478);
    }

    [Fact]
    public void ProtectedStringWithoutLength_FailsTheModelCheckNamingTheProtectedProperty()
    {
        using var provider = Provider<UnboundedNoteContext>();
        using var context = new UnboundedNoteContext(Options<UnboundedNoteContext>(provider), provider.GetRequiredService<IYafDbContextServices>());

        var act = () => context.Add(new ContactData());

        act.Should().Throw<InvalidOperationException>().WithMessage($"*'{nameof(ContactData)}.{nameof(ContactData.NoteProtected)}'*");
    }

    [Fact]
    public void ProtectedBytes_HasMaxLength_GetsTheCiphertextLength()
    {
        var contact = Contact();

        // 1 000 bytes: 40 + ⌈4 × 1 028 / 3⌉.
        contact.FindProperty(nameof(ContactData.PhotoProtected))!.GetMaxLength().Should().Be(1411);
    }

    [Theory]
    [InlineData(nameof(ContactData.CurrencyProtected), 90)]
    [InlineData(nameof(ContactData.ShareProtected), 202)]
    public void ProtectedValueObject_GetsTheLengthOfItsLongestValue(string property, int length)
    {
        var contact = Contact();

        contact.FindProperty(property)!.GetMaxLength().Should().Be(length);
    }

    [Fact]
    public void SearchableMember_MapsHashWithLength80()
    {
        var contact = Contact();

        contact.FindProperty(nameof(ContactData.EmailHash))!.GetMaxLength().Should().Be(80);
    }

    [Theory]
    [InlineData(nameof(ContactData.Note))]
    [InlineData(nameof(ContactData.Photo))]
    [InlineData(nameof(ContactData.Currency))]
    [InlineData(nameof(ContactData.Share))]
    [InlineData(nameof(ContactData.IsErased))]
    public void ClearProperty_IsNotAColumn(string property)
    {
        var contact = Contact();

        contact.FindProperty(property).Should().BeNull();
    }

    private static IEntityType Contact()
    {
        using var provider = Provider<ContactContext>();
        using var context = new ContactContext(Options<ContactContext>(provider), provider.GetRequiredService<IYafDbContextServices>());
        return context.Model.FindEntityType(typeof(ContactData))!;
    }

    private static ServiceProvider Provider<TContext>()
        where TContext : YafDbContext
    {
        var services = new ServiceCollection();
        services.AddSingleton<IExecutionContextAccessor>(FakeExecutionContext.ForUser(UserId.New(), TenantId.New()));
        services.AddSingleton(new TestClock().TimeProvider);
        services.AddYafDbContext<TContext>(options => options.UseNpgsql("Host=localhost;Database=unused"));
        return services.BuildServiceProvider();
    }

    private static DbContextOptions<TContext> Options<TContext>(ServiceProvider provider)
        where TContext : DbContext
        => provider.GetRequiredService<DbContextOptions<TContext>>();

    private sealed class ContactContext(DbContextOptions<ContactContext> options, IYafDbContextServices services) : YafDbContext(options, services)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<ContactData>(contact =>
            {
                contact.Property(data => data.NoteProtected).HasMaxLength(100);
                contact.Property(data => data.PhotoProtected).HasMaxLength(1000);
            });
            modelBuilder.ApplyYafModel(this);
        }
    }

    private sealed class UnboundedNoteContext(DbContextOptions<UnboundedNoteContext> options, IYafDbContextServices services)
        : YafDbContext(options, services)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<ContactData>(contact => contact.Property(data => data.PhotoProtected).HasMaxLength(1000));
            modelBuilder.ApplyYafModel(this);
        }
    }
}
