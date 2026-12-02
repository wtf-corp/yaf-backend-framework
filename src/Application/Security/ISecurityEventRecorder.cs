namespace YAF.Application.Security;

/// <summary>
/// Records a security-relevant fact (<c>09</c> §8): as one log record in category <c>YAF.Security</c>, on the counter
/// <c>yaf.security.events</c> and, once <c>AddYafInfrastructure</c> has replaced the default recorder, in every
/// <see cref="ISecurityEventSink"/>.
/// </summary>
/// <remarks>
/// <c>AddYafApplication</c> registers a default recorder, per scope, unless one is registered already. It fills <see cref="SecurityEvent.Id"/>,
/// <see cref="SecurityEvent.Time"/> and the members of the current execution context that the event leaves empty. The host must register
/// logging and metrics (every .NET host builder does); a host without them does not start.
/// </remarks>
public interface ISecurityEventRecorder
{
    /// <summary>Records <paramref name="securityEvent"/>.</summary>
    /// <param name="securityEvent">The event; its <see cref="SecurityEvent.Type"/> is one of <see cref="SecurityEventTypes"/>.</param>
    void Record(SecurityEvent securityEvent);
}
