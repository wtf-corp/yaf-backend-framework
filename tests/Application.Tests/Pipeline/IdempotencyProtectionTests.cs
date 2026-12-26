using System.Diagnostics.Metrics;
using System.Security.Cryptography;
using System.Text;
using Application.Tests.Registration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using YAF.Application;
using YAF.Application.Idempotency;
using YAF.Application.Pipeline;
using YAF.Application.Security.Protection;
using YAF.Core.Classification;
using YAF.Core.Ids;
using YAF.Core.Results;
using YAF.Testing;

namespace Application.Tests.Pipeline;

// 04 §6 (a stored result is "protected like any classified data"); 09 §6 (the ring of purpose idempotency); plan 0038, T9 and Q4.
public sealed class IdempotencyProtectionTests : IDisposable
{
    private const string Email = "ada@example.test";
    private static readonly TenantId s_tenant = TenantId.From(Guid.Parse("3b9e1c7a-5d2f-4e8b-a6c1-0f4d2b7e9a13"));
    private static readonly UserId s_user = UserId.New();
    private static readonly KeyedExecutionContext s_keyed = new(FakeExecutionContext.ForUser(s_user, s_tenant), "signup-41c2");

    private readonly InMemoryIdempotencyStore _store = new();
    private readonly TestKeyRing _ring = new();
    private readonly ServiceProvider _provider = new ServiceCollection().AddMetrics().BuildServiceProvider();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AResultWithPersonalData_IsStoredAsCiphertext()
    {
        await SendAsync(s_keyed);

        var stored = _store.Rows.Values.Single().Result;
        stored.ProtectedKeyId.Should().Be(TestKeyRing.KeyId);
        stored.Classification.Should().Be("Personal");
        Encoding.UTF8.GetString(stored.Value!.Value.Span).Should().NotContain(Email).And.StartWith($"test:{TestKeyRing.KeyId}:");
    }

    [Fact]
    public async Task Replay_ReturnsThePlainValue()
    {
        var first = await SendAsync(s_keyed);

        var replay = await SendAsync(s_keyed);

        replay.Value.Should().Be(first.Value);
        replay.Value.Email.Should().Be(Email);
    }

    [Fact]
    public async Task TheCiphertext_IsBoundToTenantAndKey()
    {
        await SendAsync(s_keyed);
        var row = _store.Rows.Values.Single();
        var otherTenant = TenantId.From(Guid.Parse("c4a0e6d2-8b1f-4a3e-9c5d-7e2b0f1a6d84"));
        _store.Rows[(otherTenant, "signup-41c2")] = row;
        _store.Rows[(s_tenant, "signup-9e07")] = row;

        var underOtherTenant = () => SendAsync(new(FakeExecutionContext.ForUser(s_user, otherTenant), "signup-41c2")).AsTask();
        var underOtherKey = () => SendAsync(new(FakeExecutionContext.ForUser(s_user, s_tenant), "signup-9e07")).AsTask();

        await underOtherTenant.Should().ThrowAsync<CryptographicException>();
        await underOtherKey.Should().ThrowAsync<CryptographicException>();
    }

    [Fact]
    public async Task NoRingOfPurposeIdempotency_FailsTheStart()
    {
        var builder = Host.CreateEmptyApplicationBuilder(settings: null);
        builder.Services.AddSingleton<IIdempotencyStore>(new InMemoryIdempotencyStore());
        builder.Services.AddYafApplication(app => app.AddHandlers(
            typeof(IdempotencyProtectionTests).Assembly, new HandBuiltRegistry([typeof(DeclaredRegisterCommand)], [typeof(DeclaredRegisterCommand)])));
        using var host = builder.Build();

        var start = () => host.StartAsync(Ct);

        host.Services.GetYafKeyPurposes().Should().Equal(KeyPurposes.Idempotency);
        (await start.Should().ThrowAsync<OptionsValidationException>())
            .WithMessage($"*{typeof(DeclaredRegisterCommand).FullName}*{KeyPurposes.Idempotency}*AddYafEncryption*");
    }

    [Fact]
    public async Task AResultWithoutClassifiedMembers_IsStoredInClear()
    {
        var middleware = new IdempotencyMiddleware<ReserveCommand, Result<Reservation>>(
            s_keyed, _provider.GetRequiredService<IMeterFactory>(), _store, _ring);

        await middleware.InvokeAsync(new ReserveCommand("A7"), _ => ValueTask.FromResult(Result.Success(new Reservation("A7"))), Ct);

        var stored = _store.Rows.Values.Single().Result;
        stored.ProtectedKeyId.Should().BeNull();
        stored.Classification.Should().Be("Public");
        Encoding.UTF8.GetString(stored.Value!.Value.Span).Should().Be("""{"seat":"A7"}""");
    }

    public void Dispose()
    {
        _ring.Dispose();
        _provider.Dispose();
    }

    // Each run registers under a new id, so that a replay is told from a second run by the value.
    private ValueTask<Result<RegisteredAttendee>> SendAsync(KeyedExecutionContext context) =>
        new IdempotencyMiddleware<RegisterCommand, Result<RegisteredAttendee>>(context, _provider.GetRequiredService<IMeterFactory>(), _store, _ring)
            .InvokeAsync(new RegisterCommand(Email), _ => ValueTask.FromResult(Result.Success(new RegisteredAttendee(Guid.NewGuid(), Email))), Ct);

    [Idempotent]
    internal sealed record RegisterCommand(string Email) : ICommand<Result<RegisteredAttendee>>;

    internal sealed record RegisteredAttendee(Guid Id, [property: PersonalData(PersonalDataCategory.Contact)] string Email);

    [Idempotent]
    internal sealed record ReserveCommand(string Seat) : ICommand<Result<Reservation>>;

    internal sealed record Reservation(string Seat);

    // Only its type is read.
    [Idempotent]
    private abstract record DeclaredRegisterCommand(string Email) : ICommand<Result<RegisteredAttendee>>;

    /// <summary>The rows by tenant and key.</summary>
    private sealed class InMemoryIdempotencyStore : IIdempotencyStore
    {
        public Dictionary<(TenantId, string), (string RequestName, byte[] Hash, StoredIdempotencyResult Result)> Rows { get; } = [];

        public ValueTask<IdempotencyClaim> ClaimAsync(TenantId tenant, string key, string requestName, ReadOnlyMemory<byte> payloadHash, CancellationToken ct) =>
            ValueTask.FromResult(
                !Rows.TryGetValue((tenant, key), out var row) ? IdempotencyClaim.None
                : row.RequestName == requestName && payloadHash.Span.SequenceEqual(row.Hash) ? IdempotencyClaim.Replay(row.Result)
                : IdempotencyClaim.Reused);

        public ValueTask StoreAsync(
            TenantId tenant, string key, string requestName, ReadOnlyMemory<byte> payloadHash, StoredIdempotencyResult result, CancellationToken ct)
        {
            Rows[(tenant, key)] = (requestName, payloadHash.ToArray(), result);
            return ValueTask.CompletedTask;
        }
    }

    /// <summary>AES-GCM under one generated key of purpose <c>idempotency</c>, as <c>test:k1:&lt;nonce ‖ tag ‖ ciphertext&gt;</c>.</summary>
    private sealed class TestKeyRing : IKeyRing, IDisposable
    {
        public const string KeyId = "k1";
        private readonly AesGcm _aes = new(RandomNumberGenerator.GetBytes(32), 16);

        public string CurrentKeyId(string purpose) => Only(purpose);

        public IReadOnlyList<string> KeyIds(string purpose) => [Only(purpose)];

        public string Protect(string purpose, ReadOnlySpan<byte> plaintext, ReadOnlySpan<byte> associatedData)
        {
            var data = new byte[12 + 16 + plaintext.Length];
            RandomNumberGenerator.Fill(data.AsSpan(0, 12));
            _aes.Encrypt(data.AsSpan(0, 12), plaintext, data.AsSpan(28), data.AsSpan(12, 16), associatedData);
            return $"test:{Only(purpose)}:{Convert.ToBase64String(data)}";
        }

        public byte[] Unprotect(string purpose, string value, ReadOnlySpan<byte> associatedData)
        {
            var data = Convert.FromBase64String(value[$"test:{Only(purpose)}:".Length..]);
            var plaintext = new byte[data.Length - 28];
            _aes.Decrypt(data.AsSpan(0, 12), data.AsSpan(28), data.AsSpan(12, 16), plaintext, associatedData);
            return plaintext;
        }

        public byte[] Hmac(string purpose, string keyId, ReadOnlySpan<byte> data) => throw new NotSupportedException();

        public void Dispose() => _aes.Dispose();

        private static string Only(string purpose) =>
            purpose == KeyPurposes.Idempotency ? KeyId : throw new ArgumentException($"'{purpose}' is not the purpose of this ring.", nameof(purpose));
    }
}
