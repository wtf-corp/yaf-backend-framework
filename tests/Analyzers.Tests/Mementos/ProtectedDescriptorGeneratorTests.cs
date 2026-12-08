using System.Text;
using YAF.Analyzers.Mementos;
using YAF.Application.Security.Protection;
using YAF.Core.Ids;
using YAF.Domain.Mementos;
using YAF.Domain.ValueObjects;

namespace Analyzers.Tests.Mementos;

// The description of a generated data class's protected members (05 §6, logical field ids and keys): the IProtectedData implementation
// the field protector reads, with each field's id, key and searchability, and the clear bytes, stored text and hash by position.
public sealed class ProtectedDescriptorGeneratorTests
{
    private const string Usings = """
        using YAF.Core.Classification;
        using YAF.Domain.Mementos;
        using YAF.Domain.ValueObjects;
        using YAF.Persistence.EfCore;

        namespace Probe;

        """;

    private const string Supplier = """
        [NoDataSubject("the contact belongs to a company")]
        public interface ISupplierMemento : IAggregateMemento
        {
            string Name { get; set; }

            [PersonalData(PersonalDataCategory.Contact)]
            [Searchable]
            string Email { get; set; }

            [PersonalData(PersonalDataCategory.Contact)]
            string? Phone { get; set; }
        }

        [MementoData]
        internal sealed partial class SupplierData : ISupplierMemento;
        """;

    [Fact]
    public async Task DataClass_ImplementsIProtectedDataWithFieldIds()
    {
        const string source = Supplier + """

            public interface IWarehouseMemento : IAggregateMemento
            {
                string City { get; set; }
            }

            [MementoData]
            internal sealed partial class WarehouseData : IWarehouseMemento;
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
        Data(result, "Probe.SupplierData").ProtectedFields.Should().Equal(
            new ProtectedField("ISupplierMemento.Email", FieldProtection.KeyRing, Searchable: true),
            new ProtectedField("ISupplierMemento.Phone", FieldProtection.KeyRing, Searchable: false));
        Create(result, "Probe.WarehouseData").Should().NotBeAssignableTo<IProtectedData>();
    }

    [Fact]
    public async Task FieldIdPin_ReplacesTheDefaultId()
    {
        const string source = """
            [NoDataSubject("the contact belongs to a company")]
            public interface ISupplierMemento : IAggregateMemento
            {
                [PersonalData(PersonalDataCategory.Contact)]
                [FieldId("registration.attendee-email")]
                string ContactEmail { get; set; }
            }

            [MementoData]
            internal sealed partial class SupplierData : ISupplierMemento;
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
        Data(result, "Probe.SupplierData").ProtectedFields.Should().ContainSingle()
            .Which.FieldId.Should().Be("registration.attendee-email");
    }

    [Fact]
    public async Task DefaultId_IsMementoTypeAndMember()
    {
        const string source = """
            public interface IContactMemento
            {
                [SecretData]
                string Token { get; set; }
            }

            public sealed class Speaker
            {
                [NoDataSubject("a speaker's contact is public")]
                public interface IMemento : IAggregateMemento, IContactMemento
                {
                    [PersonalData(PersonalDataCategory.Contact)]
                    string Email { get; set; }
                }
            }

            [MementoData]
            internal sealed partial class SpeakerData : Speaker.IMemento;
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
        Data(result, "Probe.SpeakerData").ProtectedFields.Select(field => field.FieldId)
            .Should().Equal("Speaker.IMemento.Email", "IContactMemento.Token");
    }

    [Fact]
    public async Task PersonalMemberOfDataSubjectOwned_UsesSubjectKey()
    {
        const string source = """
            public interface IAttendeeMemento : IAggregateMemento, IDataSubjectOwnedMemento
            {
                [PersonalData(PersonalDataCategory.Identity)]
                string Name { get; set; }

                [SensitivePersonalData(PersonalDataCategory.Health)]
                string? Diet { get; set; }
            }

            [MementoData]
            internal sealed partial class AttendeeData : IAttendeeMemento;
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
        var data = Data(result, "Probe.AttendeeData");
        data.ProtectedFields.Select(field => field.Protection).Should().Equal(FieldProtection.SubjectKey, FieldProtection.SubjectKey);
        var id = Guid.CreateVersion7();
        var subject = Guid.CreateVersion7();
        Set(data, "Id", id);
        Set(data, "DataSubjectId", subject);
        data.RowId.Should().Be(id);
        data.DataSubject.Should().Be(DataSubjectId.From(subject));
        data.MarkErased();
        data.GetType().GetProperty("IsErased")!.GetValue(data).Should().Be(true);
    }

    [Fact]
    public async Task PersonalMemberOfNoDataSubject_UsesKeyRing()
    {
        using var result = await RunAsync(Supplier);

        result.Diagnostics.Should().BeEmpty();
        var data = Data(result, "Probe.SupplierData");
        data.ProtectedFields.Select(field => field.Protection).Should().Equal(FieldProtection.KeyRing, FieldProtection.KeyRing);
        data.DataSubject.Should().BeNull();
    }

    [Fact]
    public async Task SecretMember_UsesKeyRing()
    {
        const string source = """
            public interface IAttendeeMemento : IAggregateMemento, IDataSubjectOwnedMemento
            {
                [SecretData]
                string Token { get; set; }

                [PersonalData(PersonalDataCategory.Identity)]
                [SecretData]
                string Passport { get; set; }
            }

            [MementoData]
            internal sealed partial class AttendeeData : IAttendeeMemento;
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
        Data(result, "Probe.AttendeeData").ProtectedFields.Select(field => field.Protection)
            .Should().Equal(FieldProtection.KeyRing, FieldProtection.KeyRing);
    }

    [Fact]
    public async Task ClearBytes_RoundTripEachSupportedType()
    {
        const string source = """
            public interface IVendorMemento : IAggregateMemento
            {
                [SecretData] string Text { get; set; }
                [SecretData] string? OptionalText { get; set; }
                [SecretData] byte[] Bytes { get; set; }
                EmailAddress Email { get; set; }
                EmailAddress? OptionalEmail { get; set; }
                [SecretData] Currency Currency { get; set; }
                [SecretData] Percentage Share { get; set; }
                [SecretData] Percentage? OptionalShare { get; set; }
            }

            [MementoData]
            internal sealed partial class VendorData : IVendorMemento;
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
        var data = Data(result, "Probe.VendorData");
        var clear = new (string Member, object? Value, byte[]? Bytes)[]
        {
            ("Text", "Grüße", Encoding.UTF8.GetBytes("Grüße")),
            ("OptionalText", null, null),
            ("Bytes", new byte[] { 0, 1, 255 }, [0, 1, 255]),
            ("Email", EmailAddress.Create("ada@example.org").Value, Encoding.UTF8.GetBytes("ada@example.org")),
            ("OptionalEmail", null, null),
            ("Currency", Currency.FromCode("EUR").Value, Encoding.UTF8.GetBytes("EUR")),
            ("Share", Percentage.Create(12.5m).Value, Encoding.UTF8.GetBytes("12.5")),
            ("OptionalShare", Percentage.Create(100m).Value, Encoding.UTF8.GetBytes("100")),
        };
        data.ProtectedFields.Should().HaveCount(clear.Length);
        for (var field = 0; field < clear.Length; field++)
        {
            Set(data, clear[field].Member, clear[field].Value);
            data.GetClear(field).Should().Equal(clear[field].Bytes, clear[field].Member);
            Set(data, clear[field].Member, null);
            data.SetClear(field, clear[field].Bytes);
            Get(data, clear[field].Member).Should().BeEquivalentTo(clear[field].Value, clear[field].Member);
        }

        data.Invoking(protectedData => protectedData.GetClear(clear.Length)).Should().Throw<ArgumentOutOfRangeException>();
        data.Invoking(protectedData => protectedData.SetClear(-1, null)).Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public async Task SetHash_OnlyForSearchable()
    {
        using var result = await RunAsync(Supplier);

        result.Diagnostics.Should().BeEmpty();
        var data = Data(result, "Probe.SupplierData");
        data.SetStored(0, "yaf1:k1:email");
        data.SetStored(1, "yaf1:k1:phone");
        data.SetHash(0, "k1:hash");
        data.SetHash(1, null);

        Get(data, "EmailProtected").Should().Be("yaf1:k1:email");
        Get(data, "PhoneProtected").Should().Be("yaf1:k1:phone");
        data.GetStored(1).Should().Be("yaf1:k1:phone");
        Get(data, "EmailHash").Should().Be("k1:hash");
        data.GetHash(0).Should().Be("k1:hash");
        data.GetHash(1).Should().BeNull();
        data.Invoking(protectedData => protectedData.SetHash(1, "k1:hash")).Should().Throw<InvalidOperationException>();
        data.Invoking(protectedData => protectedData.GetStored(2)).Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public async Task RefusedStoredClearValue_ThrowsCorruptState()
    {
        const string source = """
            public interface IVendorMemento : IAggregateMemento
            {
                EmailAddress Email { get; set; }
                [SecretData] Currency Currency { get; set; }
                [SecretData] Percentage Share { get; set; }
            }

            [MementoData]
            internal sealed partial class VendorData : IVendorMemento;
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
        var data = Data(result, "Probe.VendorData");
        var refused = new (string Clear, string Message)[]
        {
            ("not-an-email", "A protected EmailAddress is not valid: core.email_address.invalid."),
            ("XXX", "A protected Currency is not valid: core.currency.unknown."),
            ("250", "A protected Percentage is not valid: core.percentage.out_of_range."),
        };
        data.ProtectedFields.Should().HaveCount(refused.Length);
        for (var field = 0; field < refused.Length; field++)
        {
            var clear = Encoding.UTF8.GetBytes(refused[field].Clear);
            data.Invoking(protectedData => protectedData.SetClear(field, clear))
                .Should().Throw<CorruptStateException>().WithMessage(refused[field].Message);
        }
    }

    [Fact]
    public async Task UnsupportedType_GetClearAndSetClear_ThrowNotSupported()
    {
        const string source = """
            public interface IVendorMemento : IAggregateMemento
            {
                [SecretData] int Pin { get; set; }
            }

            [MementoData]
            internal sealed partial class VendorData : IVendorMemento;
            """;

        using var result = await RunAsync(source);

        result.Diagnostics.Should().BeEmpty();
        var data = Data(result, "Probe.VendorData");
        data.ProtectedFields.Should().ContainSingle().Which.FieldId.Should().Be("IVendorMemento.Pin");
        Set(data, "Pin", 1234);

        data.Invoking(protectedData => protectedData.GetClear(0))
            .Should().Throw<NotSupportedException>().WithMessage("Pin has a type that cannot be protected.");
        data.Invoking(protectedData => protectedData.SetClear(0, Encoding.UTF8.GetBytes("1234")))
            .Should().Throw<NotSupportedException>().WithMessage("Pin has a type that cannot be protected.");
    }

    private static Task<HarnessResult> RunAsync(string source) => GeneratorHarness.RunAsync(Usings + source, [new MementoDataGenerator()]);

    private static object Create(HarnessResult result, string name) =>
        Activator.CreateInstance(result.Assembly!.GetType(name, throwOnError: true)!)!;

    private static IProtectedData Data(HarnessResult result, string name) => Create(result, name).Should().BeAssignableTo<IProtectedData>().Subject;

    private static object? Get(object data, string member) => data.GetType().GetProperty(member)!.GetValue(data);

    private static void Set(object data, string member, object? value) => data.GetType().GetProperty(member)!.SetValue(data, value);
}
