namespace YAF.Http.Authentication;

/// <summary>The names of the API key scheme (<c>09</c> §3), which <see cref="YafHttpBuilder.AddAuthentication"/> adds when <see cref="ApiKeyAuthOptions.Enabled"/> is <see langword="true"/>.</summary>
public static class ApiKeyDefaults
{
    /// <summary>
    /// The name of the authentication scheme that a request with the header <c>X-Api-Key</c> is sent to, and of the identity it
    /// authenticates as: the stored key's owner, with <c>amr = api-key</c>.
    /// </summary>
    public const string Scheme = "ApiKey";
}
