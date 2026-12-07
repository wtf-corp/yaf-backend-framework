using System.ComponentModel.DataAnnotations;

namespace YAF.Http.Authentication;

/// <summary>
/// Whether a service accepts API keys in the header <c>X-Api-Key</c> (<c>09</c> §3). Bound from the section <c>Auth:ApiKey</c> by
/// <see cref="YafHttpBuilder.AddAuthentication"/> and validated when the host starts.
/// </summary>
/// <remarks>
/// When API keys are enabled the app must register its <see cref="IApiKeyStore"/> and a key ring with a usable key of the
/// <c>api-key-pepper</c> purpose; without either the service does not start, and the exception names what is missing.
/// </remarks>
public sealed class ApiKeyAuthOptions
{
    /// <summary>
    /// Gets or sets a value indicating whether API keys are accepted (key <c>Auth:ApiKey:Enabled</c>). The default is
    /// <see langword="false"/>.
    /// </summary>
    [Required]
    public bool Enabled { get; set; }
}
