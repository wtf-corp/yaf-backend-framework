using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using YAF.Application.Security.Protection;
using YAF.Core.Ids;
using YAF.Testing;

namespace Testing.Tests.Protection;

public sealed class FakeProtectionTests
{
    private const string Email = "attendee-0001@example.test";
    private const string Note = "Attendee 0001";

    private static readonly TenantId s_tenant = TenantId.From(Guid.CreateVersion7());

    [Fact]
    public async Task FakeKeyProvider_GeneratesA256BitKeyPerPurpose()
    {
        var provider = new FakeKeyProvider();
        var ct = TestContext.Current.CancellationToken;

        var materials = new List<byte[]>();
        foreach (var purpose in KeyPurposes.All)
        {
            var content = await provider.GetAsync(purpose, ct);

            var key = content.Keys.Should().ContainSingle().Subject;
            key.Material.Length.Should().Be(32);
            content.CurrentKeyId.Should().Be(key.Id);
            (await provider.GetAsync(purpose, ct)).Keys[0].Material.ToArray().Should().Equal(key.Material.ToArray());
            materials.Add(key.Material.ToArray());
        }

        materials.Select(Convert.ToHexString).Should().OnlyHaveUniqueItems();
        await provider.Invoking(p => p.GetAsync("unknown", ct).AsTask()).Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task FakeFieldProtector_RoundTripsAndRecordsTheRows()
    {
        var protector = new FakeFieldProtector();
        var ct = TestContext.Current.CancellationToken;
        var data = new Data(DataSubjectId.From(Guid.CreateVersion7()), Email, Note);
        var added = new ProtectedRow(data, s_tenant);

        await protector.ProtectAsync([added], ct);

        data.Stored[0].Should().NotBeNull().And.NotContain(Email);
        data.Hashes[0].Should().NotBeNull().And.NotContain(Email);
        data.Stored[1].Should().NotBeNull().And.NotContain(Note);
        data.Hashes[1].Should().BeNull();
        var stored = data.Stored[1];
        data.Clear[0] = null;
        data.Clear[1] = null;

        var loaded = new ProtectedRow(data, s_tenant);
        await protector.UnprotectAsync([loaded], ct);

        data.Clear[0].Should().Equal(Encoding.UTF8.GetBytes(Email));
        data.Clear[1].Should().Equal(Encoding.UTF8.GetBytes(Note));
        data.Erased.Should().BeFalse();

        data.Clear[1] = Encoding.UTF8.GetBytes("Attendee 0002");
        var updated = new ProtectedRow(data, s_tenant, [Encoding.UTF8.GetBytes(Email), Encoding.UTF8.GetBytes(Note)]);
        data.Stored[0] = "unchanged";
        await protector.ProtectAsync([updated], ct);

        data.Stored[0].Should().Be("unchanged");
        data.Stored[1].Should().NotBe(stored);
        protector.Protected.Should().Equal(added, updated);
        protector.Unprotected.Should().Equal(loaded);
    }

    [Fact]
    public async Task FakeFieldProtector_MarksErasedForADestroyedSubject()
    {
        var protector = new FakeFieldProtector();
        var ct = TestContext.Current.CancellationToken;
        var subject = DataSubjectId.From(Guid.CreateVersion7());
        var data = new Data(subject, Email, Note);
        await protector.ProtectAsync([new ProtectedRow(data, s_tenant)], ct);

        protector.DestroySubjectKey(subject);
        await protector.UnprotectAsync([new ProtectedRow(data, s_tenant)], ct);

        data.Clear[0].Should().BeNull();
        data.Clear[1].Should().Equal(Encoding.UTF8.GetBytes(Note));
        data.Erased.Should().BeTrue();
    }

    [Fact]
    public async Task Unprotect_TamperedValue_ThrowsCryptographicException()
    {
        var protector = new FakeFieldProtector();
        var ct = TestContext.Current.CancellationToken;
        var data = new Data(DataSubjectId.From(Guid.CreateVersion7()), Email, Note);
        await protector.ProtectAsync([new ProtectedRow(data, s_tenant)], ct);

        data.Stored[0] = "fake:not base64url!";

        await protector.Invoking(p => p.UnprotectAsync([new ProtectedRow(data, s_tenant)], ct))
            .Should().ThrowExactlyAsync<CryptographicException>();
    }

    [Fact]
    public void Fakes_ThrowInProduction()
    {
        var production = new Environment(Environments.Production);
        var development = new Environment(Environments.Development);

        FluentActions.Invoking(() => new FakeKeyProvider(production)).Should().Throw<InvalidOperationException>();
        FluentActions.Invoking(() => new FakeFieldProtector(production)).Should().Throw<InvalidOperationException>();
        FluentActions.Invoking(() => new FakeKeyProvider(development)).Should().NotThrow();
        FluentActions.Invoking(() => new FakeFieldProtector(development)).Should().NotThrow();
    }

    // A data object with a searchable subject-key field and a key-ring field.
    private sealed class Data(DataSubjectId subject, string email, string note) : IProtectedData
    {
        public byte[]?[] Clear { get; } = [Encoding.UTF8.GetBytes(email), Encoding.UTF8.GetBytes(note)];

        public string?[] Stored { get; } = new string?[2];

        public string?[] Hashes { get; } = new string?[2];

        public bool Erased { get; private set; }

        public IReadOnlyList<ProtectedField> ProtectedFields { get; } =
        [
            new("Fixture.IMemento.Email", FieldProtection.SubjectKey, Searchable: true),
            new("Fixture.IMemento.Note", FieldProtection.KeyRing, Searchable: false),
        ];

        public Guid RowId { get; } = Guid.CreateVersion7();

        public DataSubjectId? DataSubject => subject;

        public byte[]? GetClear(int field) => Clear[field];

        public void SetClear(int field, byte[]? value) => Clear[field] = value;

        public string? GetStored(int field) => Stored[field];

        public void SetStored(int field, string? value) => Stored[field] = value;

        public string? GetHash(int field) => Hashes[field];

        public void SetHash(int field, string? value) => Hashes[field] = value;

        public void MarkErased() => Erased = true;
    }

    private sealed class Environment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;

        public string ApplicationName { get; set; } = "Testing.Tests";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
