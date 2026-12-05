namespace YAF.Application.Telemetry;

/// <summary>
/// Formats an object for a log or another sink with the host's redaction policy applied to each member, by the classification of the
/// member or else of its type; an unclassified member is erased (<c>11</c> §3). <c>[LogPayload]</c> and the data of security events use it.
/// </summary>
/// <remarks>
/// <c>AddYafRedaction</c> in <c>YAF.Infrastructure</c> registers the implementation. A host without it has none, and the callers then
/// write no payload.
/// </remarks>
public interface IRedactingFormatter
{
    /// <summary>Formats <paramref name="value"/> with every classified member redacted.</summary>
    /// <param name="value">The object to format.</param>
    /// <returns>The redacted text of <paramref name="value"/>.</returns>
    string Format(object value);
}
