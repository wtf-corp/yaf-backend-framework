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

    /// <summary>
    /// Gets or sets the largest request body in bytes (key <c>Http:MaxRequestBodyBytes</c>). The default is 1 048 576 (1 MB). A larger body
    /// is refused with <c>400</c> and <c>core.request.malformed</c>; an endpoint's own <c>[RequestSizeLimit]</c> wins. At least 1.
    /// </summary>
    [Range(1, long.MaxValue)]
    public long MaxRequestBodyBytes { get; set; } = 1_048_576;

    /// <summary>
    /// Gets or sets how long a request may run (key <c>Http:RequestTimeout</c>, a time span such as <c>00:00:30</c>). The default is
    /// 30 seconds. A request still running then is cancelled and answered with <c>503</c> and <c>core.request.timeout</c>; an endpoint's
    /// own <c>[RequestTimeout]</c> wins. Between 1 millisecond and 49.17:02:47.
    /// </summary>
    [Range(typeof(TimeSpan), "00:00:00.001", "49.17:02:47")]
    public TimeSpan RequestTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Gets the addresses of the proxies whose <c>X-Forwarded-For</c> and <c>X-Forwarded-Proto</c> headers are trusted (key
    /// <c>Http:TrustedProxies</c>), such as <c>10.0.0.5</c>. Empty by default: with this and <see cref="TrustedNetworks"/> empty, no forwarded
    /// header is taken from any sender, loopback included. An entry that is not an IP address fails startup.
    /// </summary>
    public IList<string> TrustedProxies { get; } = [];

    /// <summary>
    /// Gets the networks, in CIDR notation such as <c>10.0.0.0/8</c>, of the proxies whose <c>X-Forwarded-For</c> and
    /// <c>X-Forwarded-Proto</c> headers are trusted (key <c>Http:TrustedNetworks</c>). Empty by default, as <see cref="TrustedProxies"/> is.
    /// An entry that is not a network in CIDR notation fails startup.
    /// </summary>
    public IList<string> TrustedNetworks { get; } = [];

    /// <summary>
    /// Gets or sets whether every <c>PUT</c>, <c>PATCH</c> and <c>DELETE</c> of an endpoint that dispatches a request must send
    /// <c>If-Match</c> (key <c>Http:RequireIfMatch</c>). The default is <see langword="false"/>: only a request marked
    /// <see cref="YAF.Application.Pipeline.RequiresIfMatchAttribute"/> must. A request without the header is refused before binding with
    /// <c>412</c> and <c>core.request.if_match_required</c>.
    /// </summary>
    public bool RequireIfMatch { get; set; }

    /// <summary>Gets the policies of the security headers that every response carries (section <c>Http:SecurityHeaders</c>).</summary>
    [ValidateObjectMembers]
    public SecurityHeadersOptions SecurityHeaders { get; } = new();
}
