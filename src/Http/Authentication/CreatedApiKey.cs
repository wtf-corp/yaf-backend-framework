using YAF.Core.Classification;

namespace YAF.Http.Authentication;

/// <summary>
/// A new API key as <see cref="ApiKeys.Create"/> returns it: the key to give its owner, shown once and never stored, and what the app stores.
/// </summary>
public sealed class CreatedApiKey
{
    internal CreatedApiKey(string key, StoredApiKey stored)
    {
        Key = key;
        Stored = stored;
    }

    /// <summary>
    /// Gets the key, <c>yaf_&lt;key id&gt;_&lt;secret&gt;</c>. Secret: show it to its owner once, then drop it; never store or log it. It
    /// cannot be recovered from <see cref="Stored"/>.
    /// </summary>
    [SecretData]
    public string Key { get; }

    /// <summary>Gets what the app stores for the key: its id, salt, hash, pepper key id, expiry and owner, and no secret.</summary>
    public StoredApiKey Stored { get; }

    /// <summary>Returns the key id, never the key.</summary>
    /// <returns>The value of <see cref="StoredApiKey.KeyId"/>.</returns>
    public override string ToString() => Stored.KeyId;
}
