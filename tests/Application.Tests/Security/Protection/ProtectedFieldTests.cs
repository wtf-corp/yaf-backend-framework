using YAF.Application.Security.Protection;
using YAF.Core.Ids;

namespace Application.Tests.Security.Protection;

// 04 §10 (IFieldProtector); 05 §6 (field protection, logical field ids); plan 0023, T5 and fix round 3 F1 (ProtectedRow.Originals).
public sealed class ProtectedFieldTests
{
    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void Constructor_BlankFieldId_Throws(string fieldId)
    {
        var create = () => new ProtectedField(fieldId, FieldProtection.KeyRing, Searchable: false);

        create.Should().Throw<ArgumentException>().Which.ParamName.Should().Be("FieldId");
    }

    [Fact]
    public void Constructor_UndefinedProtection_Throws()
    {
        var create = () => new ProtectedField("Speaker.IMemento.Email", (FieldProtection)42, Searchable: false);

        create.Should().Throw<ArgumentOutOfRangeException>().Which.ParamName.Should().Be("Protection");
    }

    [Fact]
    public void Equality_IsByValue()
    {
        var field = new ProtectedField("Speaker.IMemento.Email", FieldProtection.SubjectKey, Searchable: true);

        var same = new ProtectedField("Speaker.IMemento.Email", FieldProtection.SubjectKey, Searchable: true);

        same.Should().Be(field);
        same.GetHashCode().Should().Be(field.GetHashCode());
        (field with { Searchable = false }).Should().NotBe(field);
    }

    [Fact]
    public void ProtectedRow_NullData_Throws()
    {
        var create = () => new ProtectedRow(null!, TenantId.New());

        create.Should().Throw<ArgumentNullException>().Which.ParamName.Should().Be("Data");
    }

    [Fact]
    public void ProtectedRow_Originals_DefaultToNone()
    {
        var row = new ProtectedRow(new EmptyData(), TenantId.New());

        row.Originals.Should().BeNull();
    }

    private sealed class EmptyData : IProtectedData
    {
        public IReadOnlyList<ProtectedField> ProtectedFields => [];

        public Guid RowId => Guid.Empty;

        public DataSubjectId? DataSubject => null;

        public byte[]? GetClear(int field) => throw new ArgumentOutOfRangeException(nameof(field));

        public void SetClear(int field, byte[]? value) => throw new ArgumentOutOfRangeException(nameof(field));

        public string? GetStored(int field) => throw new ArgumentOutOfRangeException(nameof(field));

        public void SetStored(int field, string? value) => throw new ArgumentOutOfRangeException(nameof(field));

        public string? GetHash(int field) => throw new ArgumentOutOfRangeException(nameof(field));

        public void SetHash(int field, string? value) => throw new ArgumentOutOfRangeException(nameof(field));

        public void MarkErased()
        {
        }
    }
}
