namespace YAF.Http.Authentication;

/// <summary>
/// Where the app keeps its API keys (<c>09</c> §3): a required extension point when API keys are enabled
/// (<see cref="ApiKeyAuthOptions.Enabled"/>). The app stores each <see cref="StoredApiKey"/> that <see cref="ApiKeys.Create"/> returns and
/// gives it back, unchanged, by its key id.
/// </summary>
/// <remarks>Without a registered store, a service with API keys enabled does not start, and the exception names this interface.</remarks>
public interface IApiKeyStore
{
    /// <summary>Finds the stored key with the id <paramref name="keyId"/>.</summary>
    /// <param name="keyId">The key id, as <see cref="ApiKeys.TryParse"/> gave it.</param>
    /// <param name="ct">Cancels the lookup.</param>
    /// <returns>The stored key whose <see cref="StoredApiKey.KeyId"/> is exactly <paramref name="keyId"/>; <see langword="null"/> when there
    /// is none with that id. The handler refuses a stored key of any other id as unknown.</returns>
    ValueTask<StoredApiKey?> FindAsync(string keyId, CancellationToken ct);
}
