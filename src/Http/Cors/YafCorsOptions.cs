namespace YAF.Http.Cors;

/// <summary>
/// The origins that may call the service from a browser (<c>08</c> §6). Bound from the section <c>Cors</c> by
/// <see cref="YafHttpBuilder.AddCors"/>, validated at startup.
/// </summary>
public sealed class YafCorsOptions
{
    /// <summary>
    /// Gets the origins whose cross-origin calls are allowed (key <c>Cors:AllowedOrigins</c>), each a scheme, host and optional port such as
    /// <c>https://app.example.com</c>. Empty by default: no origin is allowed until listed. <c>*</c> allows every origin and fails startup
    /// outside Development; it must be the only entry, and next to any other it fails startup in every environment. Configuration files
    /// merge lists by index, so a <c>*</c> in one file can meet the origins of another. An entry that is neither an origin nor <c>*</c>,
    /// such as one with a path or a trailing slash, fails startup. Credentials are never allowed, whatever is listed.
    /// </summary>
    [Origins]
    public IList<string> AllowedOrigins { get; } = [];
}
