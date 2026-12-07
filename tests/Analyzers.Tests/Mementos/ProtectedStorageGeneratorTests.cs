using System.ComponentModel.DataAnnotations.Schema;
using System.Reflection;
using YAF.Analyzers.Mementos;
using YAF.Domain.ValueObjects;

namespace Analyzers.Tests.Mementos;

// The storage shape of a protected memento member (05 §6, "Where it happens"): the mapped ciphertext column, the mapped hash column of a
// searchable member and the unmapped clear property that implements the memento member.
public sealed class ProtectedStorageGeneratorTests
{
    private const string Usings = """
        using YAF.Core.Classification;
        using YAF.Domain.Mementos;
        using YAF.Domain.ValueObjects;
        using YAF.Persistence.EfCore;

        namespace Probe;

        """;

    [Fact]
    public async Task PersonalMember_EmitsProtectedColumnAndUnmappedClearProperty()
    {
        const string source = """
            [NoDataSubject("the contact belongs to a company")]
            public interface ISupplierMemento : IAggregateMemento
            {
                [PersonalData(PersonalDataCategory.Contact)]
                string Email { get; set; }
            }

            [MementoData]
            internal sealed partial class SupplierData : ISupplierMemento;
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
        var data = Declared(Type(result, "Probe.SupplierData"));
        data.Keys.Should().BeEquivalentTo("Email", "EmailProtected");
        data["EmailProtected"].PropertyType.Should().Be<string>();
        new NullabilityInfoContext().Create(data["EmailProtected"]).ReadState.Should().Be(NullabilityState.Nullable);
        IsMapped(data["EmailProtected"]).Should().BeTrue();
        data["Email"].PropertyType.Should().Be<string>();
        IsMapped(data["Email"]).Should().BeFalse();
    }

    [Fact]
    public async Task SearchableMember_EmitsHashColumn()
    {
        const string source = """
            [NoDataSubject("the contact belongs to a company")]
            public interface ISupplierMemento : IAggregateMemento
            {
                [PersonalData(PersonalDataCategory.Contact)]
                [Searchable]
                string Email { get; set; }
            }

            [MementoData]
            internal sealed partial class SupplierData : ISupplierMemento;
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
        var data = Declared(Type(result, "Probe.SupplierData"));
        data.Keys.Should().BeEquivalentTo("Email", "EmailProtected", "EmailHash");
        data["EmailHash"].PropertyType.Should().Be<string>();
        new NullabilityInfoContext().Create(data["EmailHash"]).ReadState.Should().Be(NullabilityState.Nullable);
        IsMapped(data["EmailHash"]).Should().BeTrue();
    }

    [Fact]
    public async Task StoredInClearMember_EmitsPlainProperty()
    {
        const string source = """
            [NoDataSubject("the contact belongs to a company")]
            public interface ISupplierMemento : IAggregateMemento
            {
                [PersonalData(PersonalDataCategory.Identity)]
                [StoredInClear("the supplier list is sorted by contact name")]
                string ContactName { get; set; }
            }

            [MementoData]
            internal sealed partial class SupplierData : ISupplierMemento;
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
        var data = Declared(Type(result, "Probe.SupplierData"));
        data.Keys.Should().BeEquivalentTo("ContactName");
        IsMapped(data["ContactName"]).Should().BeTrue();
    }

    [Fact]
    public async Task TypeLevelClassification_IsProtected()
    {
        const string source = """
            [NoDataSubject("the contact belongs to a company")]
            public interface ISupplierMemento : IAggregateMemento
            {
                EmailAddress Contact { get; set; }
                EmailAddress? Deputy { get; set; }
            }

            [MementoData]
            internal sealed partial class SupplierData : ISupplierMemento;
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
        var data = Declared(Type(result, "Probe.SupplierData"));
        data.Keys.Should().BeEquivalentTo("Contact", "ContactProtected", "Deputy", "DeputyProtected");
        data["Contact"].PropertyType.Should().Be<EmailAddress>();
        IsMapped(data["Contact"]).Should().BeFalse();
        IsMapped(data["Deputy"]).Should().BeFalse();
    }

    [Fact]
    public async Task SecretMember_IsProtected()
    {
        const string source = """
            public interface IIntegrationMemento : IAggregateMemento
            {
                [SecretData]
                string Token { get; set; }
            }

            [MementoData]
            internal sealed partial class IntegrationData : IIntegrationMemento;
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
        var data = Declared(Type(result, "Probe.IntegrationData"));
        data.Keys.Should().BeEquivalentTo("Token", "TokenProtected");
        IsMapped(data["Token"]).Should().BeFalse();
    }

    [Fact]
    public async Task InternalMember_IsPlain()
    {
        const string source = """
            public interface IIntegrationMemento : IAggregateMemento
            {
                [InternalData]
                string Endpoint { get; set; }
            }

            [MementoData]
            internal sealed partial class IntegrationData : IIntegrationMemento;
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
        var data = Declared(Type(result, "Probe.IntegrationData"));
        data.Keys.Should().BeEquivalentTo("Endpoint");
        IsMapped(data["Endpoint"]).Should().BeTrue();
    }

    [Fact]
    public async Task DataSubjectOwned_EmitsUnmappedIsErased()
    {
        const string source = """
            public interface IAttendeeMemento : IAggregateMemento, IDataSubjectOwnedMemento
            {
                [PersonalData(PersonalDataCategory.Identity)]
                string Name { get; set; }
            }

            [MementoData]
            internal sealed partial class AttendeeData : IAttendeeMemento;
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
        var data = Declared(Type(result, "Probe.AttendeeData"));
        data.Keys.Should().BeEquivalentTo("DataSubjectId", "IsErased", "Name", "NameProtected");
        IsMapped(data["IsErased"]).Should().BeFalse();
        IsMapped(data["DataSubjectId"]).Should().BeTrue();
    }

    private static Task<HarnessResult> RunAsync(string source) => GeneratorHarness.RunAsync(Usings + source, [new MementoDataGenerator()]);

    private static Type Type(HarnessResult result, string name) => result.Assembly!.GetType(name, throwOnError: true)!;

    // The public properties the data class declares itself; inherited ones are the base class's.
    private static Dictionary<string, PropertyInfo> Declared(Type data) =>
        data.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly).ToDictionary(property => property.Name);

    private static bool IsMapped(PropertyInfo property) => property.GetCustomAttribute<NotMappedAttribute>() is null;
}
