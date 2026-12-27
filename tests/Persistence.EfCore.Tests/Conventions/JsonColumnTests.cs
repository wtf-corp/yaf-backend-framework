using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Context;
using YAF.Core.Classification;
using YAF.Core.Ids;
using YAF.Persistence.EfCore;
using YAF.Testing;

namespace Persistence.EfCore.Tests.Conventions;

// A [JsonColumn] member is a jsonb column with a value comparer that sees an in-place change (05 §2, §10); a member whose classification
// needs protection at rest is refused when the model is built, since the column would hold it in clear. The model is built with Npgsql over a
// connection string that is never opened.
public sealed class JsonColumnTests
{
    [Fact]
    public void AMarkedMember_IsJsonb()
    {
        using var scope = new Scope<NoteData>();

        var script = scope.Context.Database.GenerateCreateScript();

        script.Should().Contain("\"Settings\" jsonb NOT NULL,").And.Contain("\"Badges\" jsonb NOT NULL");
        scope.Context.Model.FindEntityType(typeof(Badge)).Should().BeNull();
    }

    [Fact]
    public void AnInPlaceChange_IsDetected()
    {
        using var scope = new Scope<NoteData>();
        var note = new NoteData { Id = Guid.CreateVersion7(), Badges = [new Badge { Label = "speaker" }] };
        var entry = scope.Context.Attach(note);

        note.Badges.Add(new Badge { Label = "organiser" });
        scope.Context.ChangeTracker.DetectChanges();

        entry.Property(data => data.Badges).IsModified.Should().BeTrue();
    }

    [Fact]
    public void AnUnchangedValue_IsNotModified()
    {
        using var scope = new Scope<NoteData>();
        var entry = scope.Context.Attach(new NoteData { Id = Guid.CreateVersion7(), Badges = [new Badge { Label = "speaker" }] });

        scope.Context.ChangeTracker.DetectChanges();

        entry.Property(data => data.Badges).IsModified.Should().BeFalse();
    }

    [Fact]
    public void APersonalMember_ThrowsAtModelBuild()
    {
        using var scope = new Scope<PersonalNoteData>();

        var act = () => scope.Context.Add(new PersonalNoteData());

        act.Should().Throw<InvalidOperationException>().WithMessage($"*{nameof(PersonalNoteData)}.{nameof(PersonalNoteData.Contacts)}*");
    }

    [Fact]
    public void AMemberOfASecretType_ThrowsAtModelBuild()
    {
        using var scope = new Scope<SecretNoteData>();

        var act = () => scope.Context.Add(new SecretNoteData());

        act.Should().Throw<InvalidOperationException>().WithMessage($"*{nameof(SecretNoteData)}.{nameof(SecretNoteData.Credentials)}*");
    }

    [Fact]
    public void AMemberWhoseMementoMemberIsSensitive_ThrowsAtModelBuild()
    {
        using var scope = new Scope<HealthNoteData>();

        var act = () => scope.Context.Add(new HealthNoteData());

        act.Should().Throw<InvalidOperationException>().WithMessage($"*{nameof(HealthNoteData)}.{nameof(HealthNoteData.Needs)}*");
    }

    [Fact]
    public void APersonalMemberStoredInClear_IsJsonb()
    {
        using var scope = new Scope<ClearNoteData>();
        scope.Context.Add(new ClearNoteData { Id = Guid.CreateVersion7() });

        var script = scope.Context.Database.GenerateCreateScript();

        script.Should().Contain("\"Contacts\" jsonb NOT NULL");
    }

    [Fact]
    public void AClassifiedElement_ThrowsAtModelBuild()
    {
        using var scope = new Scope<VaultNoteData>();

        var act = () => scope.Context.Add(new VaultNoteData());

        act.Should().Throw<InvalidOperationException>().WithMessage($"*{nameof(VaultNoteData)}.{nameof(VaultNoteData.Items)}*");
    }

    [Fact]
    public void AClassifiedNestedMember_ThrowsAtModelBuild()
    {
        using var scope = new Scope<ContactNoteData>();

        var act = () => scope.Context.Add(new ContactNoteData());

        act.Should().Throw<InvalidOperationException>().WithMessage($"*{nameof(ContactNoteData)}.{nameof(ContactNoteData.Contact)}*");
    }

    [Fact]
    public void ANullableClassifiedStruct_ThrowsAtModelBuild()
    {
        using var scope = new Scope<PinNoteData>();

        var act = () => scope.Context.Add(new PinNoteData());

        act.Should().Throw<InvalidOperationException>().WithMessage($"*{nameof(PinNoteData)}.{nameof(PinNoteData.Pin)}*");
    }

    [Fact]
    public void AStoredInClearMemberHoldingASecret_ThrowsAtModelBuild()
    {
        using var scope = new Scope<ClearVaultNoteData>();

        var act = () => scope.Context.Add(new ClearVaultNoteData());

        act.Should().Throw<InvalidOperationException>().WithMessage($"*{nameof(ClearVaultNoteData)}.{nameof(ClearVaultNoteData.Items)}*");
    }

    [Fact]
    public void AStoredInClearMemberHoldingNestedPersonalData_IsJsonb()
    {
        using var scope = new Scope<ClearContactNoteData>();
        scope.Context.Add(new ClearContactNoteData { Id = Guid.CreateVersion7() });

        var script = scope.Context.Database.GenerateCreateScript();

        script.Should().Contain("\"Contact\" jsonb NOT NULL");
    }

    [Fact]
    public void AClassifiedDerivedType_ThrowsAtModelBuild()
    {
        using var scope = new Scope<ChannelNoteData>();

        var act = () => scope.Context.Add(new ChannelNoteData());

        act.Should().Throw<InvalidOperationException>().WithMessage($"*{nameof(ChannelNoteData)}.{nameof(ChannelNoteData.Channel)}*classification*");
    }

    [Fact]
    public void AnOpenMember_ThrowsAtModelBuild()
    {
        using var scope = new Scope<ExtrasNoteData>();

        var act = () => scope.Context.Add(new ExtrasNoteData());

        act.Should().Throw<InvalidOperationException>().WithMessage($"*{nameof(ExtrasNoteData)}.{nameof(ExtrasNoteData.Extras)}*declaration*");
    }

    [Fact]
    public void StoredInClearOnTheDataClassOnly_ThrowsWhenTheMementoMemberIsPersonal()
    {
        using var scope = new Scope<MementoContactNoteData>();

        var act = () => scope.Context.Add(new MementoContactNoteData());

        act.Should().Throw<InvalidOperationException>().WithMessage($"*{nameof(MementoContactNoteData)}.{nameof(MementoContactNoteData.Contact)}*");
    }

    [Fact]
    public void ANestedClassClassifiedOnlyOnItsInterface_ThrowsAtModelBuild()
    {
        using var scope = new Scope<KeyNoteData>();

        var act = () => scope.Context.Add(new KeyNoteData());

        act.Should().Throw<InvalidOperationException>().WithMessage($"*{nameof(KeyNoteData)}.{nameof(KeyNoteData.Keys)}*classification*");
    }

    [Fact]
    public void AnOverriddenClassifiedProperty_ThrowsAtModelBuild()
    {
        using var scope = new Scope<CodeNoteData>();

        var act = () => scope.Context.Add(new CodeNoteData());

        act.Should().Throw<InvalidOperationException>().WithMessage($"*{nameof(CodeNoteData)}.{nameof(CodeNoteData.Code)}*classification*");
    }

    [Theory]
    [InlineData(nameof(ExtensionNoteData))]
    [InlineData(nameof(TypeConverterNoteData))]
    [InlineData(nameof(MemberConverterNoteData))]
    [InlineData(nameof(AbstractNoteData))]
    [InlineData(nameof(InterfaceNoteData))]
    public void AnUndeclaredPart_ThrowsAtModelBuild(string data)
    {
        _ = new AnyConverter<string>();    // shows CA1812 that the converter, named only in attributes, is used
        var act = Build(data);

        act.Should().Throw<InvalidOperationException>().WithMessage($"*'{data}.Value'*declaration*");
    }

    internal sealed class Badge
    {
        public string Label { get; set; } = string.Empty;
    }

    internal sealed class Preferences
    {
        public bool Compact { get; set; }

        public List<string> Tracks { get; set; } = [];
    }

    [SecretData]
    internal sealed class Credentials
    {
        public string Token { get; set; } = string.Empty;
    }

    internal sealed class Contact
    {
        [PersonalData(PersonalDataCategory.Contact)]
        public string Email { get; set; } = string.Empty;
    }

    [SecretData]
    internal struct Pin
    {
        public int Value { get; set; }
    }

    [JsonDerivedType(typeof(EmailChannel), "email")]
    internal abstract class Channel
    {
        public bool Muted { get; set; }
    }

    internal sealed class EmailChannel : Channel
    {
        [PersonalData(PersonalDataCategory.Contact)]
        public string Email { get; set; } = string.Empty;
    }

    internal interface IContactNoteMemento
    {
        [PersonalData(PersonalDataCategory.Contact)]
        Contact Contact { get; set; }
    }

    internal interface IKeyMemento
    {
        [SecretData]
        string Token { get; set; }
    }

    internal sealed class Key : IKeyMemento
    {
        public string Token { get; set; } = string.Empty;
    }

    internal class Coded
    {
        [SecretData]
        public virtual string Code { get; set; } = string.Empty;
    }

    internal sealed class Recoded : Coded
    {
        public override string Code { get; set; } = string.Empty;
    }

    internal sealed class Bag
    {
        [JsonExtensionData]
        public Dictionary<string, JsonElement> Rest { get; set; } = [];
    }

    [JsonConverter(typeof(AnyConverter<Wrapped>))]
    internal sealed class Wrapped
    {
        public string Text { get; set; } = string.Empty;
    }

    internal sealed class Labelled
    {
        [JsonConverter(typeof(AnyConverter<string>))]
        public string Text { get; set; } = string.Empty;
    }

    internal abstract class Shape
    {
        public int Sides { get; set; }
    }

    internal interface IShape
    {
        int Sides { get; }
    }

    // Written by a converter of its own, which the walk cannot see into; it is never run.
    internal sealed class AnyConverter<T> : JsonConverter<T>
    {
        public override T? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => throw new NotSupportedException();

        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) => throw new NotSupportedException();
    }

    internal interface IHealthNoteMemento
    {
        [SensitivePersonalData(PersonalDataCategory.Health)]
        List<string> Needs { get; set; }
    }

    [SharedAcrossTenants("test fixture")]
    internal sealed class NoteData
    {
        public Guid Id { get; set; }

        [JsonColumn]
        public Preferences Settings { get; set; } = new();

        [JsonColumn]
        public List<Badge> Badges { get; set; } = [];
    }

    [SharedAcrossTenants("test fixture")]
    internal sealed class PersonalNoteData
    {
        public Guid Id { get; set; }

        [JsonColumn]
        [PersonalData(PersonalDataCategory.Contact)]
        public List<string> Contacts { get; set; } = [];
    }

    [SharedAcrossTenants("test fixture")]
    internal sealed class SecretNoteData
    {
        public Guid Id { get; set; }

        [JsonColumn]
        public Credentials Credentials { get; set; } = new();
    }

    [SharedAcrossTenants("test fixture")]
    internal sealed class HealthNoteData : IHealthNoteMemento
    {
        public Guid Id { get; set; }

        [JsonColumn]
        public List<string> Needs { get; set; } = [];
    }

    [SharedAcrossTenants("test fixture")]
    internal sealed class ClearNoteData
    {
        public Guid Id { get; set; }

        [JsonColumn]
        [PersonalData(PersonalDataCategory.Contact)]
        [StoredInClear("test fixture")]
        public List<string> Contacts { get; set; } = [];
    }

    [SharedAcrossTenants("test fixture")]
    internal sealed class VaultNoteData
    {
        public Guid Id { get; set; }

        [JsonColumn]
        public List<Credentials> Items { get; set; } = [new Credentials()];
    }

    [SharedAcrossTenants("test fixture")]
    internal sealed class ContactNoteData
    {
        public Guid Id { get; set; }

        [JsonColumn]
        public Contact Contact { get; set; } = new();
    }

    [SharedAcrossTenants("test fixture")]
    internal sealed class PinNoteData
    {
        public Guid Id { get; set; }

        [JsonColumn]
        public Pin? Pin { get; set; } = new Pin();
    }

    [SharedAcrossTenants("test fixture")]
    internal sealed class ClearVaultNoteData
    {
        public Guid Id { get; set; }

        [JsonColumn]
        [PersonalData(PersonalDataCategory.Contact)]
        [StoredInClear("test fixture")]
        public List<Credentials> Items { get; set; } = [];
    }

    [SharedAcrossTenants("test fixture")]
    internal sealed class ClearContactNoteData
    {
        public Guid Id { get; set; }

        [JsonColumn]
        [PersonalData(PersonalDataCategory.Contact)]
        [StoredInClear("test fixture")]
        public Contact Contact { get; set; } = new();
    }

    [SharedAcrossTenants("test fixture")]
    internal sealed class ChannelNoteData
    {
        public Guid Id { get; set; }

        [JsonColumn]
        public Channel Channel { get; set; } = new EmailChannel();
    }

    [SharedAcrossTenants("test fixture")]
    internal sealed class ExtrasNoteData
    {
        public Guid Id { get; set; }

        [JsonColumn]
        public Dictionary<string, object> Extras { get; set; } = [];
    }

    [SharedAcrossTenants("test fixture")]
    internal sealed class MementoContactNoteData : IContactNoteMemento
    {
        public Guid Id { get; set; }

        [JsonColumn]
        [StoredInClear("test fixture")]
        public Contact Contact { get; set; } = new();
    }

    [SharedAcrossTenants("test fixture")]
    internal sealed class KeyNoteData
    {
        public Guid Id { get; set; }

        [JsonColumn]
        public List<Key> Keys { get; set; } = [new Key()];
    }

    [SharedAcrossTenants("test fixture")]
    internal sealed class CodeNoteData
    {
        public Guid Id { get; set; }

        [JsonColumn]
        public Recoded Code { get; set; } = new();
    }

    [SharedAcrossTenants("test fixture")]
    internal sealed class ExtensionNoteData
    {
        public Guid Id { get; set; }

        [JsonColumn]
        public Bag Value { get; set; } = new();
    }

    [SharedAcrossTenants("test fixture")]
    internal sealed class TypeConverterNoteData
    {
        public Guid Id { get; set; }

        [JsonColumn]
        public Wrapped Value { get; set; } = new();
    }

    [SharedAcrossTenants("test fixture")]
    internal sealed class MemberConverterNoteData
    {
        public Guid Id { get; set; }

        [JsonColumn]
        public Labelled Value { get; set; } = new();
    }

    [SharedAcrossTenants("test fixture")]
    internal sealed class AbstractNoteData
    {
        public Guid Id { get; set; }

        [JsonColumn]
        public Shape? Value { get; set; }
    }

    [SharedAcrossTenants("test fixture")]
    internal sealed class InterfaceNoteData
    {
        public Guid Id { get; set; }

        [JsonColumn]
        public IShape? Value { get; set; }
    }

    // Builds the model of a context over the named data class and adds a row of it.
    private static Action Build(string data) => data switch
    {
        nameof(ExtensionNoteData) => () => Build(new ExtensionNoteData()),
        nameof(TypeConverterNoteData) => () => Build(new TypeConverterNoteData()),
        nameof(MemberConverterNoteData) => () => Build(new MemberConverterNoteData()),
        nameof(AbstractNoteData) => () => Build(new AbstractNoteData()),
        nameof(InterfaceNoteData) => () => Build(new InterfaceNoteData()),
        _ => throw new ArgumentOutOfRangeException(nameof(data), data, "Not a fixture of the theory."),
    };

    private static void Build<TData>(TData row)
        where TData : class
    {
        using var scope = new Scope<TData>();
        scope.Context.Add(row);
    }

    private sealed class NoteContext<TData>(DbContextOptions<NoteContext<TData>> options, IYafDbContextServices services)
        : YafDbContext(options, services)
        where TData : class
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<TData>();
            modelBuilder.ApplyYafModel(this);
        }
    }

    private sealed class Scope<TData> : IDisposable
        where TData : class
    {
        private readonly ServiceProvider _provider;

        public Scope()
        {
            var services = new ServiceCollection();
            services.AddSingleton<IExecutionContextAccessor>(FakeExecutionContext.ForUser(UserId.New(), TenantId.New()));
            services.AddSingleton(new TestClock().TimeProvider);
            services.AddYafDbContext<NoteContext<TData>>(options => options.UseNpgsql("Host=localhost;Database=unused"));
            _provider = services.BuildServiceProvider();
            Context = new NoteContext<TData>(
                _provider.GetRequiredService<DbContextOptions<NoteContext<TData>>>(), _provider.GetRequiredService<IYafDbContextServices>());
        }

        public NoteContext<TData> Context { get; }

        public void Dispose()
        {
            Context.Dispose();
            _provider.Dispose();
        }
    }
}
