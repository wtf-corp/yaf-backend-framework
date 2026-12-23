using System.ComponentModel.DataAnnotations;

namespace YAF.Http.Headers;

/// <summary>
/// The policies of the security headers that every response carries (<c>08</c> §6). Bound from the section <c>Http:SecurityHeaders</c> as
/// part of <see cref="HttpOptions"/>. A configured value replaces the default; an empty one fails startup, so that no header is left out.
/// </summary>
public sealed class SecurityHeadersOptions
{
    /// <summary>
    /// Gets or sets the value of the <c>Content-Security-Policy</c> header (key <c>Http:SecurityHeaders:ContentSecurityPolicy</c>). The
    /// default is <c>default-src 'none'; frame-ancestors 'none'</c>: a response may load nothing and be framed by nothing.
    /// </summary>
    [Required]
    public string ContentSecurityPolicy { get; set; } = "default-src 'none'; frame-ancestors 'none'";

    /// <summary>
    /// Gets or sets the value of the <c>Referrer-Policy</c> header (key <c>Http:SecurityHeaders:ReferrerPolicy</c>). The default is
    /// <c>no-referrer</c>.
    /// </summary>
    [Required]
    public string ReferrerPolicy { get; set; } = "no-referrer";

    /// <summary>
    /// Gets or sets the value of the <c>Permissions-Policy</c> header (key <c>Http:SecurityHeaders:PermissionsPolicy</c>). The default,
    /// <c>accelerometer=(), camera=(), geolocation=(), microphone=(), payment=(), usb=()</c>, allows none of these features.
    /// </summary>
    [Required]
    public string PermissionsPolicy { get; set; } = "accelerometer=(), camera=(), geolocation=(), microphone=(), payment=(), usb=()";
}
