namespace YAF.Application.Security;

/// <summary>
/// Receives every recorded security event, for a SIEM or incident tooling (<c>09</c> §8). Register sinks together with
/// <c>AddYafInfrastructure</c>, whose recorder calls them; a host with a sink and only the default recorder does not start.
/// </summary>
public interface ISecurityEventSink
{
    /// <summary>Writes <paramref name="securityEvent"/>, with its id, time and context already filled.</summary>
    /// <param name="securityEvent">The recorded event.</param>
    void Write(SecurityEvent securityEvent);
}
