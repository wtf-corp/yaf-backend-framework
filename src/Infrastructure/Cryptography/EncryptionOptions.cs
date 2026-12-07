using System.ComponentModel.DataAnnotations;
using YAF.Core.Classification;

namespace YAF.Infrastructure.Cryptography;

/// <summary>
/// The key rings of field protection and their provider, bound from the section <c>Encryption</c> by
/// <see cref="YafEncryptionServiceCollectionExtensions.AddYafEncryption"/> (<c>10</c> §2; <c>05</c> §6, Keys; <c>09</c> §6).
/// </summary>
/// <remarks>
/// Each purpose of <c>KeyPurposes.All</c> has a ring of its own. A key is 256 random bits, base64 in configuration, under an id of
/// <c>[a-z0-9-]{1,32}</c>. A key's value never changes in place: rotation adds a key under a new id, makes it current, re-encrypts, and only
/// then removes the old one.
/// </remarks>
public sealed class EncryptionOptions
{
    /// <summary>
    /// Gets or sets the key of the key provider that supplies the rings (key <c>Encryption:KeyProvider</c>): <c>configuration</c> reads them
    /// from <see cref="Keys"/> and <see cref="Current"/>; another provider is registered by its package under its own key. A key no package
    /// registered fails startup naming the package to reference.
    /// </summary>
    public string KeyProvider { get; set; } = "configuration";

    /// <summary>
    /// Gets the keys of each ring by purpose and key id (keys <c>Encryption:Keys:&lt;purpose&gt;:&lt;id&gt;</c>), each base64 of 32 random
    /// bytes. Read by the <c>configuration</c> provider. Secret: from the secret store, never from a committed file. A key that is not base64,
    /// or an id outside <c>[a-z0-9-]{1,32}</c>, fails startup naming the key.
    /// </summary>
    [SecretData]
    public IDictionary<string, IDictionary<string, string>> Keys { get; } = new Dictionary<string, IDictionary<string, string>>(StringComparer.Ordinal);

    /// <summary>
    /// Gets the id of the current key of each ring by purpose (keys <c>Encryption:Current:&lt;purpose&gt;</c>): the key that protects and
    /// hashes new values. Any key of <see cref="Keys"/> still decrypts. Read by the <c>configuration</c> provider.
    /// </summary>
    public IDictionary<string, string> Current { get; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>
    /// Gets or sets whether a host in Development without a key for a ring it needs uses a random key for the process (key
    /// <c>Encryption:AllowEphemeralKey</c>). Values protected under it cannot be read by another process. Off by default.
    /// </summary>
    public bool AllowEphemeralKey { get; set; }

    /// <summary>
    /// Gets or sets how many seconds an unwrapped subject key stays in memory (key <c>Encryption:SubjectKeyCacheSeconds</c>); a destroyed
    /// subject key is evicted at the latest when its entry expires. At least 1.
    /// </summary>
    [Range(1, int.MaxValue)]
    public int SubjectKeyCacheSeconds { get; set; } = 60;
}
