namespace YAF.Application.Security.Protection;

/// <summary>
/// The purposes of the key ring (<c>09</c> §6). Each purpose has a ring of its own, so a key serves one purpose only: the field encryption
/// key never hashes, the lookup key never encrypts. Use these constants wherever a purpose is passed to <see cref="IKeyRing"/>,
/// <see cref="IKeyProvider"/> or <see cref="KeyPurposeServiceCollectionExtensions.AddYafKeyPurpose"/>.
/// </summary>
public static class KeyPurposes
{
    /// <summary><c>encryption</c>: field encryption at rest and the wrapping of subject keys (<c>05</c> §6).</summary>
    public const string Encryption = "encryption";

    /// <summary><c>lookup</c>: the keyed hashes of <c>[Searchable]</c> members (<c>05</c> §6).</summary>
    public const string Lookup = "lookup";

    /// <summary><c>redaction</c>: the keyed pseudonyms of logs and traces (<c>11</c> §3).</summary>
    public const string Redaction = "redaction";

    /// <summary><c>api-key-pepper</c>: the pepper of stored API key hashes (<c>09</c> §3).</summary>
    public const string ApiKeyPepper = "api-key-pepper";

    /// <summary><c>messaging</c>: outbox and job payloads that hold classified members (<c>05</c> §4).</summary>
    public const string Messaging = "messaging";

    /// <summary><c>audit</c>: the signatures of audit checkpoints (<c>05</c> §7).</summary>
    public const string Audit = "audit";

    /// <summary><c>idempotency</c>: stored results of idempotent commands whose type has a classified member (<c>04</c> §6).</summary>
    public const string Idempotency = "idempotency";

    /// <summary>Every purpose, in the order of <c>09</c> §6. A purpose not in this list is refused.</summary>
    public static IReadOnlyList<string> All { get; } = [Encryption, Lookup, Redaction, ApiKeyPepper, Messaging, Audit, Idempotency];
}
