using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Options;
using YAF.Http.Headers;

namespace YAF.Http;

/// <summary>
/// HTTP behaviour of a YAF service. Bound from the section <c>Http</c> by <see cref="YafHttpExtensions.AddYafHttp(Microsoft.Extensions.Hosting.IHostApplicationBuilder)"/>, validated at startup.
/// </summary>
public sealed class HttpOptions
{
    /// <summary>
    /// Gets or sets the status of a problem document whose errors are all <see cref="YAF.Core.Results.ErrorKind.Validation"/>
    /// (key <c>Http:ValidationStatusCode</c>). The default is 400; 422 is the one other value allowed, any other value fails startup.
    /// </summary>
    [Range(100, 599)]
    public int ValidationStatusCode { get; set; } = 400;

    /// <summary>Gets the policies of the security headers that every response carries (section <c>Http:SecurityHeaders</c>).</summary>
    [ValidateObjectMembers]
    public SecurityHeadersOptions SecurityHeaders { get; } = new();
}
